using System.Runtime.InteropServices;

namespace VeriArc.SevenZip;

/// <summary>アーカイブ内の 1 項目。</summary>
public sealed class ArchiveEntry
{
    public int Index { get; init; }
    /// <summary>アーカイブに記録されているパス (区切りは \ に正規化済み、無害化前)。</summary>
    public string Path { get; set; } = "";
    public bool IsDir { get; init; }
    public ulong Size { get; init; }
    public ulong PackedSize { get; init; }
    public DateTime? MTime { get; init; }
    public DateTime? CTime { get; init; }
    public uint Attrib { get; init; }
    public uint? Crc { get; init; }
    public bool Encrypted { get; init; }
    public string? Method { get; init; }
    public bool IsSymLink { get; init; }
    public bool IsAltStream { get; init; }
    public bool IsAnti { get; init; }
    public bool SplitBefore { get; init; }
    public bool SplitAfter { get; init; }
    public override string ToString() => Path;
}

/// <summary>展開時のコールバック先。</summary>
public interface IExtractSink
{
    /// <summary>項目の書き込み先を返す。null ならこの項目は書き込まない (ディレクトリ・スキップ)。</summary>
    Stream? OpenEntry(ArchiveEntry entry);
    /// <summary>1 項目の処理結果。OpenEntry で返したストリームはこの前に閉じられている。</summary>
    void EntryDone(ArchiveEntry entry, OperationResult result, long written, uint crc, bool hadStream);
    void Progress(ulong completed, ulong total);
    /// <summary>展開中にパスワードが必要になった。null を返すと中止。</summary>
    string? GetPassword();
}

public sealed class OpenOptions
{
    /// <summary>ZIP のファイル名の文字コードを指定する (65001 = UTF-8, 932 = Shift_JIS)。null なら 7-Zip の既定。</summary>
    public int? ZipCodePage { get; set; }
    /// <summary>パスワードの問い合わせ (引数: 2 回目以降なら true)。null を返すと中止。</summary>
    public Func<bool, string?>? PasswordProvider { get; set; }
    /// <summary>あらかじめ分かっているパスワード (前回の入力など)。</summary>
    public string? Password { get; set; }
    /// <summary>この形式名を最優先で試す。</summary>
    public string? FormatHint { get; set; }
    /// <summary>自己解凍形式 (exe) などの先頭に別データがあるアーカイブを探す範囲。</summary>
    public long MaxStartOffset { get; set; } = 1L << 24;
    public CancellationToken Cancel { get; set; }
}

public sealed class ArchiveOpenException : Exception
{
    public bool WrongPassword { get; }
    public bool NotAnArchive { get; }
    public ArchiveOpenException(string message, bool wrongPassword = false, bool notAnArchive = false) : base(message)
    {
        WrongPassword = wrongPassword;
        NotAnArchive = notAnArchive;
    }
}

/// <summary>7z.dll で開いたアーカイブ。スレッドを跨いで使わないこと (MTA の 1 スレッドで開いて使う)。</summary>
public sealed class SevenZipArchive : IDisposable
{
    // アーカイブとして扱わない形式 (実行ファイル・ディスクイメージの区画・文書など)。明示されたときだけ使う
    private static readonly HashSet<string> NonArchiveFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "PE", "TE", "ELF", "MachO", "MBR", "GPT", "APM", "FAT", "NTFS", "Ext", "APFS", "HFS", "VHD", "VHDX", "VMDK",
        "VDI", "QCOW", "LVM", "LP", "UEFIc", "UEFIf", "Mub", "Compound", "IHex", "Hash", "Split", "Base64", "Sparse",
        "SWF", "SWFc", "FLV", "COFF", "AVB", "Dmg",
    };
    // 先頭に別データ (自己解凍の exe など) があっても探して開ける形式
    private static readonly string[] EmbeddedFormats = ["7z", "Rar5", "Rar", "zip", "Cab", "Arj"];

    private IInArchive? _arc;
    private readonly Stream _stream;
    private readonly InStreamWrapper _inWrap;
    private readonly OpenCallback _openCb;
    private readonly OpenOptions _options;

    public string ArchivePath { get; }
    public ArchiveFormat Format { get; }
    public List<ArchiveEntry> Entries { get; } = new();
    public ArchiveErrorFlags ErrorFlags { get; private set; }
    public ArchiveErrorFlags WarningFlags { get; private set; }
    public string? ErrorMessage { get; private set; }
    public ulong PhysicalSize { get; private set; }
    public ulong TailSize { get; private set; }
    public ulong StartOffset { get; private set; }
    public bool IsSolid { get; private set; }
    public bool IsMultiVolume { get; private set; }
    /// <summary>開くときにパスワードが必要だった (ファイル名まで暗号化されている)。</summary>
    public bool HeadersEncrypted => _openCb.PasswordAsked;
    public string? Password { get => _openCb.Password; set => _openCb.Password = value; }
    /// <summary>実際に読んだ分割ファイル (先頭を含む)。</summary>
    public IReadOnlyList<string> Volumes => _openCb.OpenedVolumes;

    private SevenZipArchive(string path, Stream stream, InStreamWrapper wrap, OpenCallback cb, IInArchive arc, ArchiveFormat fmt, OpenOptions opt)
    {
        ArchivePath = path;
        _stream = stream;
        _inWrap = wrap;
        _openCb = cb;
        _arc = arc;
        Format = fmt;
        _options = opt;
    }

    /// <summary>
    /// アーカイブを開く。<paramref name="volumeParts"/> を渡すと、連番分割 (.001, .002...) を連結して 1 つとして開く。
    /// </summary>
    public static SevenZipArchive Open(string path, OpenOptions? options = null, IReadOnlyList<string>? volumeParts = null)
    {
        options ??= new OpenOptions();
        SevenZipLibrary.EnsureLoaded();
        Stream stream = volumeParts is { Count: > 1 }
            ? new ConcatReadStream(volumeParts)
            : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
        try
        {
            return OpenCore(path, stream, options, volumeParts);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static SevenZipArchive OpenCore(string path, Stream stream, OpenOptions options, IReadOnlyList<string>? volumeParts)
    {
        var header = new byte[Math.Min(stream.Length, 1 << 16)];
        stream.Position = 0;
        stream.ReadExactly(header);

        // 連番分割の場合は「.001」を除いた名前で形式を判断する
        string logicalName = Path.GetFileName(path);
        if (volumeParts is { Count: > 0 } && VolumeNames.TryParseNumbered(logicalName, out var baseName, out _)) logicalName = baseName;
        var candidates = OrderCandidates(header, logicalName, options.FormatHint);

        var cb = new OpenCallback(path, options);
        if (volumeParts is { Count: > 0 }) cb.OpenedVolumes.AddRange(volumeParts);
        else cb.OpenedVolumes.Add(path);
        var wrap = new InStreamWrapper(stream, own: false);
        bool passwordFailed = false;
        var errors = new List<string>();

        foreach (var (fmt, scanStart) in candidates)
        {
            options.Cancel.ThrowIfCancellationRequested();
            IInArchive? arc = null;
            IntPtr maxPtr = IntPtr.Zero;
            try
            {
                arc = SevenZipLibrary.CreateInArchive(fmt);
                if (options.ZipCodePage is int cp && fmt.Name.Equals("zip", StringComparison.OrdinalIgnoreCase))
                {
                    try { SevenZipLibrary.SetProperties(arc, [new("cp", (uint)cp)]); } catch { /* 古い 7z.dll */ }
                }
                stream.Position = 0;
                if (scanStart)
                {
                    maxPtr = Marshal.AllocHGlobal(8);
                    Marshal.WriteInt64(maxPtr, options.MaxStartOffset);
                }
                bool askedBefore = cb.PasswordAsked;
                int hr = arc.Open(wrap, maxPtr, cb);
                if (hr == HResult.E_ABORT)
                {
                    Release(arc);
                    if (cb.UserCanceledPassword) throw new OperationCanceledException("パスワードの入力が取り消されました。");
                    throw new OperationCanceledException();
                }
                if (hr != HResult.S_OK)
                {
                    if (cb.PasswordAsked && !askedBefore) passwordFailed = true;
                    if (hr != HResult.S_FALSE) errors.Add($"{fmt.Name}: 0x{hr:X8}");
                    arc.Close();
                    Release(arc);
                    continue;
                }
                var result = new SevenZipArchive(path, stream, wrap, cb, arc, fmt, options);
                result.ReadArchiveInfo();
                if (result.ErrorFlags.HasFlag(ArchiveErrorFlags.IsNotArc) && result.Entries.Count == 0)
                {
                    arc.Close();
                    result._arc = null;
                    Release(arc);
                    continue;
                }
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                errors.Add($"{fmt.Name}: {e.Message}");
                if (arc != null) { try { arc.Close(); } catch { } Release(arc); }
            }
            finally
            {
                if (maxPtr != IntPtr.Zero) Marshal.FreeHGlobal(maxPtr);
            }
        }

        if (passwordFailed)
            throw new ArchiveOpenException("パスワードが違うか、アーカイブのヘッダーが壊れています。", wrongPassword: true);
        throw new ArchiveOpenException(
            "アーカイブとして開けませんでした (未対応の形式か、ファイルの先頭部分が壊れています)。" +
            (errors.Count > 0 ? "\n" + string.Join("\n", errors.Take(5)) : ""), notAnArchive: true);
    }

    private static List<(ArchiveFormat fmt, bool scan)> OrderCandidates(byte[] header, string fileName, string? hint)
    {
        var all = SevenZipLibrary.Formats;
        var result = new List<(ArchiveFormat, bool)>();
        var seen = new HashSet<int>();
        void Add(ArchiveFormat f, bool scan)
        {
            if (seen.Add(f.Index * 2 + (scan ? 1 : 0))) result.Add((f, scan));
        }

        if (hint != null && SevenZipLibrary.FindFormat(hint) is { } h) Add(h, false);

        // 1) 先頭のシグネチャが一致する形式
        foreach (var f in all)
        {
            if (NonArchiveFormats.Contains(f.Name)) continue;
            foreach (var sig in f.Signatures)
            {
                int off = f.SignatureOffset;
                if (sig.Length > 0 && off + sig.Length <= header.Length && header.AsSpan(off, sig.Length).SequenceEqual(sig))
                {
                    Add(f, false);
                    break;
                }
            }
        }

        // 2) 拡張子が一致する形式 (.tar.gz → gz と tar の両方を見る)
        string lower = fileName.ToLowerInvariant();
        foreach (var f in all)
        {
            if (NonArchiveFormats.Contains(f.Name)) continue;
            foreach (var ext in f.Extensions)
            {
                string e = ext.TrimStart('(').TrimEnd(')').ToLowerInvariant();
                if (e.Length > 0 && lower.EndsWith("." + e)) { Add(f, false); break; }
            }
        }

        // 3) 先頭に別データがあるもの (自己解凍 exe、ダウンロード途中のゴミが付いたファイルなど)
        foreach (var name in EmbeddedFormats)
            if (SevenZipLibrary.FindFormat(name) is { } f) Add(f, true);
        return result;
    }

    private void ReadArchiveInfo()
    {
        IntPtr pv = PropVariant.Alloc();
        try
        {
            object? Arc(uint id)
            {
                PropVariant.Clear(pv);
                return _arc!.GetArchiveProperty(id, pv) == 0 ? PropVariant.Read(pv) : null;
            }
            ErrorFlags = (ArchiveErrorFlags)(uint)(Arc(PropId.ErrorFlags) as ulong? ?? 0);
            WarningFlags = (ArchiveErrorFlags)(uint)(Arc(PropId.WarningFlags) as ulong? ?? 0);
            ErrorMessage = Arc(PropId.Error) as string;
            PhysicalSize = Arc(PropId.PhySize) as ulong? ?? 0;
            TailSize = Arc(PropId.TailSize) as ulong? ?? 0;
            StartOffset = Arc(PropId.Offset) is ulong so ? so : Arc(PropId.Offset) is long sl && sl > 0 ? (ulong)sl : 0;
            IsSolid = Arc(PropId.Solid) is true;
            IsMultiVolume = (Arc(PropId.NumVolumes) as ulong? ?? 1) > 1 || _openCb.OpenedVolumes.Count > 1;

            _arc!.GetNumberOfItems(out uint n);
            Entries.Capacity = (int)n;
            for (uint i = 0; i < n; i++)
            {
                object? P(uint id)
                {
                    PropVariant.Clear(pv);
                    return _arc.GetProperty(i, id, pv) == 0 ? PropVariant.Read(pv) : null;
                }
                string path = (P(PropId.Path) as string ?? "").Replace('/', '\\');
                if (path.Length == 0) path = DefaultItemName();
                uint attrib = (uint)(P(PropId.Attrib) as ulong? ?? 0);
                Entries.Add(new ArchiveEntry
                {
                    Index = (int)i,
                    Path = path,
                    IsDir = P(PropId.IsDir) is true,
                    Size = P(PropId.Size) as ulong? ?? 0,
                    PackedSize = P(PropId.PackSize) as ulong? ?? 0,
                    MTime = P(PropId.MTime) as DateTime?,
                    CTime = P(PropId.CTime) as DateTime?,
                    Attrib = attrib,
                    Crc = P(PropId.Crc) is ulong c ? (uint)c : null,
                    Encrypted = P(PropId.Encrypted) is true,
                    Method = P(PropId.Method) as string,
                    IsSymLink = P(PropId.SymLink) is string { Length: > 0 },
                    IsAltStream = P(PropId.IsAltStream) is true,
                    IsAnti = P(PropId.IsAnti) is true,
                    SplitBefore = P(PropId.SplitBefore) is true,
                    SplitAfter = P(PropId.SplitAfter) is true,
                });
            }
        }
        finally { PropVariant.Free(pv); }
    }

    /// <summary>gz など 1 ファイルだけの形式で名前が記録されていない場合の名前 (archive.tar.gz → archive.tar)。</summary>
    private string DefaultItemName()
    {
        string name = Path.GetFileName(ArchivePath);
        if (Volumes.Count > 1 && VolumeNames.TryParseNumbered(name, out var b, out _)) name = b;
        string ext = Path.GetExtension(name).ToLowerInvariant();
        string stem = Path.GetFileNameWithoutExtension(name);
        return ext switch
        {
            ".tgz" or ".tbz" or ".tbz2" or ".txz" or ".tzst" or ".taz" or ".tlz" => stem + ".tar",
            "" => name + "~",
            _ => stem,
        };
    }

    /// <summary>
    /// 展開 (またはテスト)。indices が null なら全項目。項目ごとの結果は sink.EntryDone に届く。
    /// 戻り値は 7z.dll の HRESULT (0 = 正常終了)。
    /// </summary>
    public int Extract(IReadOnlyList<int>? indices, IExtractSink sink, bool test, CancellationToken cancel)
    {
        if (_arc == null) throw new ObjectDisposedException(nameof(SevenZipArchive));
        var cb = new ExtractCallback(this, sink, test, cancel);
        IntPtr idx = IntPtr.Zero;
        uint count = uint.MaxValue;
        try
        {
            if (indices != null)
            {
                var sorted = indices.Distinct().Order().Select(i => (uint)i).ToArray();
                count = (uint)sorted.Length;
                if (count == 0) return 0;
                idx = Marshal.AllocHGlobal(sorted.Length * 4);
                Marshal.Copy(sorted.Select(u => (int)u).ToArray(), 0, idx, sorted.Length);
            }
            int hr = _arc.Extract(idx, count, test ? 1 : 0, cb);
            cb.FinishCurrent();
            if (cb.Fatal != null) throw new IOException(cb.Fatal.Message, cb.Fatal);
            if (cancel.IsCancellationRequested) throw new OperationCanceledException(cancel);
            return hr;
        }
        finally
        {
            if (idx != IntPtr.Zero) Marshal.FreeHGlobal(idx);
        }
    }

    public void Dispose()
    {
        if (_arc != null)
        {
            try { _arc.Close(); } catch { }
            Release(_arc);
            _arc = null;
        }
        _openCb.Dispose();
        _inWrap.Dispose();
        _stream.Dispose();
    }

    private static void Release(object o)
    {
        try { Marshal.FinalReleaseComObject(o); } catch { }
    }

    // ------------------------------------------------------------------ コールバック

    [ComVisible(true)]
    private sealed class OpenCallback : IArchiveOpenCallback, IArchiveOpenVolumeCallback, ICryptoGetTextPassword, IDisposable
    {
        private readonly string _firstPath;
        private readonly OpenOptions _opt;
        private readonly List<InStreamWrapper> _extra = new();
        public List<string> OpenedVolumes { get; } = new();
        public bool PasswordAsked { get; private set; }
        public bool UserCanceledPassword { get; private set; }
        public string? Password { get; set; }
        private int _asks;

        public OpenCallback(string firstPath, OpenOptions opt)
        {
            _firstPath = Path.GetFullPath(firstPath);
            _opt = opt;
            Password = opt.Password;
        }

        public int SetTotal(IntPtr files, IntPtr bytes) => HResult.S_OK;
        public int SetCompleted(IntPtr files, IntPtr bytes) => _opt.Cancel.IsCancellationRequested ? HResult.E_ABORT : HResult.S_OK;

        public int GetProperty(uint propID, IntPtr value)
        {
            if (propID == PropId.Name) PropVariant.WriteString(value, Path.GetFileName(_firstPath));
            else PropVariant.WriteEmpty(value);
            return HResult.S_OK;
        }

        public int GetStream(string name, out IInStream? inStream)
        {
            inStream = null;
            try
            {
                string p = Path.IsPathRooted(name) ? name : Path.Combine(Path.GetDirectoryName(_firstPath)!, name);
                if (!File.Exists(p)) return HResult.S_FALSE;
                var w = new InStreamWrapper(new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16));
                _extra.Add(w);
                string full = Path.GetFullPath(p);
                if (!OpenedVolumes.Contains(full, StringComparer.OrdinalIgnoreCase)) OpenedVolumes.Add(full);
                inStream = w;
                return HResult.S_OK;
            }
            catch
            {
                return HResult.S_FALSE;
            }
        }

        public int CryptoGetTextPassword(out string? password)
        {
            PasswordAsked = true;
            // 候補の形式ごとに何度も呼ばれるので、一度入力されたものを使い回す (誤りの再入力は呼び出し側で開き直す)
            if (Password == null)
            {
                Password = _opt.PasswordProvider?.Invoke(_asks > 0);
                _asks++;
            }
            password = Password;
            if (password == null)
            {
                UserCanceledPassword = true;
                return HResult.E_ABORT;
            }
            return HResult.S_OK;
        }

        public void Dispose()
        {
            foreach (var w in _extra) w.Dispose();
            _extra.Clear();
        }
    }

    [ComVisible(true)]
    private sealed class ExtractCallback : IArchiveExtractCallback, ICryptoGetTextPassword
    {
        private readonly SevenZipArchive _owner;
        private readonly IExtractSink _sink;
        private readonly bool _test;
        private readonly CancellationToken _cancel;
        private ulong _total;
        private ArchiveEntry? _current;
        private OutStreamWrapper? _out;
        private Stream? _outStream;
        private bool _currentHasStream;
        public Exception? Fatal { get; private set; }

        public ExtractCallback(SevenZipArchive owner, IExtractSink sink, bool test, CancellationToken cancel)
        {
            _owner = owner;
            _sink = sink;
            _test = test;
            _cancel = cancel;
        }

        public int SetTotal(ulong total) { _total = total; return HResult.S_OK; }

        public unsafe int SetCompleted(IntPtr completeValue)
        {
            if (_cancel.IsCancellationRequested) return HResult.E_ABORT;
            if (completeValue != IntPtr.Zero)
            {
                try { _sink.Progress(*(ulong*)completeValue, _total); } catch { }
            }
            return HResult.S_OK;
        }

        public int GetStream(uint index, out ISequentialOutStream? outStream, int askExtractMode)
        {
            outStream = null;
            if (_cancel.IsCancellationRequested) return HResult.E_ABORT;
            try
            {
                CloseCurrentStream();
                _current = index < _owner.Entries.Count ? _owner.Entries[(int)index] : null;
                _currentHasStream = false;
                if (_current == null || askExtractMode != AskMode.Extract || _test) return HResult.S_OK;
                var s = _sink.OpenEntry(_current);
                if (s != null)
                {
                    _outStream = s;
                    _out = new OutStreamWrapper(s, own: false);
                    _currentHasStream = true;
                    outStream = _out;
                }
                return HResult.S_OK;
            }
            catch (Exception e)
            {
                Fatal = e;
                return HResult.E_FAIL;
            }
        }

        public int PrepareOperation(int askExtractMode) => HResult.S_OK;

        public int SetOperationResult(int opRes)
        {
            try
            {
                long written = _out?.Written ?? 0;
                uint crc = _out?.Crc ?? 0;
                var writeErr = _out?.Error;
                CloseCurrentStream();
                if (_current != null)
                {
                    var result = (OperationResult)opRes;
                    if (writeErr != null && result == OperationResult.OK) result = OperationResult.Unavailable;
                    _sink.EntryDone(_current, result, written, crc, _currentHasStream);
                }
                _current = null;
                return _cancel.IsCancellationRequested ? HResult.E_ABORT : HResult.S_OK;
            }
            catch (Exception e)
            {
                Fatal = e;
                return HResult.E_FAIL;
            }
        }

        public int CryptoGetTextPassword(out string? password)
        {
            if (_owner.Password == null) _owner.Password = _sink.GetPassword();
            password = _owner.Password;
            return password == null ? HResult.E_ABORT : HResult.S_OK;
        }

        private void CloseCurrentStream()
        {
            if (_outStream != null)
            {
                try { _outStream.Dispose(); } catch (Exception e) { Fatal ??= e; }
                _outStream = null;
            }
            _out = null;
        }

        /// <summary>中断などで SetOperationResult が呼ばれずに終わった項目を閉じる。</summary>
        public void FinishCurrent()
        {
            if (_current != null && _out != null)
            {
                long written = _out.Written;
                uint crc = _out.Crc;
                CloseCurrentStream();
                try { _sink.EntryDone(_current, OperationResult.UnexpectedEnd, written, crc, true); } catch { }
            }
            else CloseCurrentStream();
            _current = null;
        }
    }
}
