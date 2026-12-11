using System.Diagnostics;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using VeriArc.SevenZip;

namespace VeriArc.Compression;

public sealed class CompressOptions
{
    /// <summary>7z / zip / tar</summary>
    public string Format { get; set; } = "zip";
    /// <summary>0 (無圧縮) 〜 9 (最高)。</summary>
    public int Level { get; set; } = 5;
    public string? Password { get; set; }
    /// <summary>7z でファイル名も暗号化する。</summary>
    public bool EncryptNames { get; set; } = true;
    /// <summary>作成後に全ファイルを展開し、元ファイルと CRC を照合する。</summary>
    public bool Verify { get; set; } = true;
    public bool Solid { get; set; } = true;
    /// <summary>0 = 自動。</summary>
    public int Threads { get; set; }
    /// <summary>同名のアーカイブがあるときに上書きする (既定は「名前 (2)」にする)。</summary>
    public bool Overwrite { get; set; }
}

public sealed record CompressProgress(string Phase, long Completed, long Total, string? Current = null);

public sealed class CompressReport
{
    public string OutputPath { get; set; } = "";
    public int Files { get; set; }
    public int Directories { get; set; }
    public long InputBytes { get; set; }
    public long OutputBytes { get; set; }
    public bool Verified { get; set; }
    public string? Error { get; set; }
    public bool Canceled { get; set; }
    public List<string> Warnings { get; } = new();
    public TimeSpan Elapsed { get; set; }
    public bool Success => Error == null && !Canceled;
}

/// <summary>
/// 7z.dll で圧縮する。一時ファイルに書き、検証 (全ファイルを展開して元ファイルの CRC と照合) が
/// 済んでから本来の名前にする。途中で失敗・中止しても、壊れたアーカイブが本来の名前で残ることはない。
/// </summary>
public static class ArchiveCreator
{
    private sealed class Item
    {
        public string ArchivePath = "";
        public string FullPath = "";
        public bool IsDir;
        public long Size;
        public FileAttributes Attributes;
        public DateTime MTime, CTime, ATime;
        public uint? Crc;
        public long ReadBytes;
    }

    public static readonly string[] SupportedFormats = ["zip", "7z", "tar"];

    public static CompressReport Create(string outputPath, IReadOnlyList<string> sources, CompressOptions opt,
                                        IProgress<CompressProgress>? progress = null, CancellationToken cancel = default)
    {
        var sw = Stopwatch.StartNew();
        var report = new CompressReport();
        string? tmp = null;
        try
        {
            outputPath = Path.GetFullPath(outputPath);
            string fmtName = opt.Format.ToLowerInvariant();
            if (!SupportedFormats.Contains(fmtName)) throw new NotSupportedException($"この形式では作成できません: {opt.Format}");
            if (opt.Password != null && fmtName == "tar") throw new NotSupportedException("tar はパスワードに対応していません。");
            var format = SevenZipLibrary.FindFormat(fmtName) ?? throw new NotSupportedException($"7z.dll に {fmtName} がありません。");

            progress?.Report(new("ファイルを確認しています", 0, 0));
            var items = Collect(sources, outputPath, report, cancel);
            if (items.Count == 0) throw new InvalidOperationException("圧縮するファイルがありません。");
            report.Files = items.Count(i => !i.IsDir);
            report.Directories = items.Count(i => i.IsDir);
            report.InputBytes = items.Sum(i => i.Size);

            string dir = Path.GetDirectoryName(outputPath)!;
            Directory.CreateDirectory(dir);
            tmp = Path.Combine(dir, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}"[..Math.Min(200, Path.GetFileName(outputPath).Length + 10)] + ".veriarc-tmp");

            WriteArchive(format, tmp, items, opt, progress, cancel);
            report.OutputBytes = new FileInfo(tmp).Length;

            if (opt.Verify)
            {
                Verify(tmp, fmtName, items, opt, progress, cancel);
                report.Verified = true;
            }

            string final = opt.Overwrite ? outputPath : Extraction.ArchiveExtractor.UniquePath(outputPath, false);
            File.Move(tmp, final, overwrite: opt.Overwrite);
            tmp = null;
            report.OutputPath = final;
        }
        catch (OperationCanceledException) { report.Canceled = true; }
        catch (Exception e) { report.Error = e.Message; }
        finally
        {
            if (tmp != null) { try { File.Delete(tmp); } catch { } }
        }
        report.Elapsed = sw.Elapsed;
        return report;
    }

    /// <summary>出力ファイル名の候補 (選択した 1 項目の名前、複数ならその親フォルダの名前)。</summary>
    public static string SuggestName(IReadOnlyList<string> sources, string ext)
    {
        string first = Path.GetFullPath(sources[0]).TrimEnd('\\');
        string dir = Path.GetDirectoryName(first) ?? first;
        string stem;
        if (sources.Count == 1) stem = Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first);
        else stem = Path.GetFileName(dir.TrimEnd('\\'));
        if (string.IsNullOrEmpty(stem)) stem = "archive";
        return Path.Combine(dir, stem + "." + ext);
    }

    private static List<Item> Collect(IReadOnlyList<string> sources, string outputPath, CompressReport report, CancellationToken cancel)
    {
        var items = new List<Item>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in sources)
        {
            string src = Path.GetFullPath(raw).TrimEnd('\\');
            string name = Path.GetFileName(src);
            if (string.IsNullOrEmpty(name)) name = src.Replace(":", "").Replace("\\", "");   // ドライブ直下
            if (!names.Add(name))
            {
                string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
                for (int n = 2; ; n++) if (names.Add($"{stem} ({n}){ext}")) { name = $"{stem} ({n}){ext}"; break; }
            }
            if (File.Exists(src)) items.Add(FromFile(new FileInfo(src), name));
            else if (Directory.Exists(src)) AddDir(new DirectoryInfo(src), name, items, outputPath, report, cancel);
            else report.Warnings.Add($"見つかりません: {src}");
        }
        return items;
    }

    private static void AddDir(DirectoryInfo d, string archivePath, List<Item> items, string outputPath, CompressReport report, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        items.Add(new Item
        {
            ArchivePath = archivePath, FullPath = d.FullName, IsDir = true, Attributes = d.Attributes,
            MTime = d.LastWriteTimeUtc, CTime = d.CreationTimeUtc, ATime = d.LastAccessTimeUtc,
        });
        foreach (var fsi in d.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false }))
        {
            if ((fsi.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                report.Warnings.Add($"シンボリックリンク/ジャンクションは辿りません: {fsi.FullName}");
                continue;
            }
            string ap = archivePath + "\\" + fsi.Name;
            if (fsi is DirectoryInfo sub) AddDir(sub, ap, items, outputPath, report, cancel);
            else if (fsi is FileInfo f)
            {
                if (string.Equals(f.FullName, outputPath, StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".veriarc-tmp", StringComparison.OrdinalIgnoreCase)) continue;
                items.Add(FromFile(f, ap));
            }
        }
    }

    private static Item FromFile(FileInfo f, string archivePath) => new()
    {
        ArchivePath = archivePath, FullPath = f.FullName, Size = f.Length, Attributes = f.Attributes,
        MTime = f.LastWriteTimeUtc, CTime = f.CreationTimeUtc, ATime = f.LastAccessTimeUtc,
    };

    private static void WriteArchive(ArchiveFormat format, string path, List<Item> items, CompressOptions opt,
                                     IProgress<CompressProgress>? progress, CancellationToken cancel)
    {
        var outArc = SevenZipLibrary.CreateOutArchive(format);
        try
        {
            var props = new List<KeyValuePair<string, object>>();
            string f = format.Name.ToLowerInvariant();
            if (f is "7z" or "zip")
            {
                props.Add(new("x", (uint)Math.Clamp(opt.Level, 0, 9)));
                props.Add(new("mt", opt.Threads > 0 ? (object)(uint)opt.Threads : "on"));
            }
            if (f == "7z")
            {
                props.Add(new("s", opt.Solid));
                if (opt.Password != null) props.Add(new("he", opt.EncryptNames));
            }
            if (f == "zip")
            {
                props.Add(new("cu", true));   // ファイル名を UTF-8 で記録 (どの環境でも文字化けしない)
                if (opt.Password != null) props.Add(new("em", "AES256"));
            }
            SevenZipLibrary.SetProperties(outArc, props);

            using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20);
            using var outWrap = new OutStreamWrapper(fs, own: false);
            var cb = new UpdateCallback(items, opt.Password, progress, cancel);
            int hr;
            try
            {
                hr = outArc.UpdateItems(outWrap, (uint)items.Count, cb);
            }
            finally
            {
                cb.CloseAll();
            }
            cancel.ThrowIfCancellationRequested();
            if (cb.Error != null) throw new IOException(cb.Error, cb.Exception);
            if (outWrap.Error != null) throw new IOException($"書き込みに失敗しました: {outWrap.Error.Message}", outWrap.Error);
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
            fs.Flush(flushToDisk: true);
            // 圧縮中に書き換えられたファイルがないか (サイズ・更新日時)
            foreach (var it in items.Where(i => !i.IsDir))
            {
                var fi = new FileInfo(it.FullPath);
                if (!fi.Exists || fi.Length != it.Size || fi.LastWriteTimeUtc != it.MTime)
                    throw new IOException($"圧縮中にファイルが変更されました: {it.FullPath}");
            }
        }
        finally
        {
            try { Marshal.FinalReleaseComObject(outArc); } catch { }
        }
    }

    /// <summary>作ったアーカイブを開き直して全ファイルを展開し、元ファイルの CRC・サイズと照合する。</summary>
    private static void Verify(string path, string format, List<Item> items, CompressOptions opt,
                               IProgress<CompressProgress>? progress, CancellationToken cancel)
    {
        progress?.Report(new("検証中", 0, 1));
        using var arc = SevenZipArchive.Open(path, new OpenOptions { FormatHint = format, Password = opt.Password, Cancel = cancel });
        if (arc.ErrorFlags != ArchiveErrorFlags.None)
            throw new InvalidDataException("検証失敗: 作成したアーカイブに異常があります (" + Extraction.ArchiveExtractor.DescribeFlags(arc.ErrorFlags) + ")");
        var expected = items.Where(i => !i.IsDir).ToDictionary(i => i.ArchivePath.Replace('/', '\\'), StringComparer.Ordinal);
        var sink = new VerifySink(opt.Password, progress);
        int hr = arc.Extract(null, sink, false, cancel);
        if (hr != 0) throw new InvalidDataException($"検証失敗: 展開できませんでした (0x{hr:X8})");
        int matched = 0;
        foreach (var e in arc.Entries.Where(e => !e.IsDir))
        {
            if (!expected.TryGetValue(e.Path, out var src)) throw new InvalidDataException($"検証失敗: 予定外の項目 {e.Path}");
            if (!sink.Results.TryGetValue(e.Index, out var r)) throw new InvalidDataException($"検証失敗: 展開されなかった項目 {e.Path}");
            if (r.Result != OperationResult.OK) throw new InvalidDataException($"検証失敗: {e.Path} ({r.Result})");
            if (r.Size != src.Size) throw new InvalidDataException($"検証失敗: {e.Path} のサイズが一致しません");
            if (src.Crc is uint c && r.Crc != c) throw new InvalidDataException($"検証失敗: {e.Path} の内容が元ファイルと一致しません");
            matched++;
        }
        if (matched != expected.Count) throw new InvalidDataException($"検証失敗: ファイル数が一致しません ({matched} / {expected.Count})");
    }

    private sealed class VerifySink(string? password, IProgress<CompressProgress>? progress) : IExtractSink
    {
        public Dictionary<int, (OperationResult Result, long Size, uint Crc)> Results { get; } = new();
        private long _last;
        public Stream? OpenEntry(ArchiveEntry entry) => entry.IsDir ? null : Stream.Null;
        public void EntryDone(ArchiveEntry entry, OperationResult result, long written, uint crc, bool hadStream) =>
            Results[entry.Index] = (result, written, crc);
        public void Progress(ulong completed, ulong total)
        {
            long now = Environment.TickCount64;
            if (now - _last < 80) return;
            _last = now;
            progress?.Report(new("検証中", (long)completed, (long)total));
        }
        public string? GetPassword() => password;
    }

    [ComVisible(true)]
    private sealed class UpdateCallback : IArchiveUpdateCallback, ICryptoGetTextPassword2, ICryptoGetTextPassword
    {
        private readonly List<Item> _items;
        private readonly string? _password;
        private readonly IProgress<CompressProgress>? _progress;
        private readonly CancellationToken _cancel;
        private readonly List<(InStreamWrapper w, Item item)> _open = new();
        private ulong _total;
        private long _last;
        private string? _current;
        public string? Error { get; private set; }
        public Exception? Exception { get; private set; }

        public UpdateCallback(List<Item> items, string? password, IProgress<CompressProgress>? progress, CancellationToken cancel)
        {
            _items = items;
            _password = password;
            _progress = progress;
            _cancel = cancel;
        }

        public int SetTotal(ulong total) { _total = total; return HResult.S_OK; }

        public unsafe int SetCompleted(IntPtr completeValue)
        {
            if (_cancel.IsCancellationRequested) return HResult.E_ABORT;
            long now = Environment.TickCount64;
            if (completeValue != IntPtr.Zero && now - _last >= 80)
            {
                _last = now;
                _progress?.Report(new("圧縮中", (long)*(ulong*)completeValue, (long)_total, _current));
            }
            return HResult.S_OK;
        }

        public unsafe int GetUpdateItemInfo(uint index, IntPtr newData, IntPtr newProps, IntPtr indexInArchive)
        {
            if (newData != IntPtr.Zero) *(int*)newData = 1;
            if (newProps != IntPtr.Zero) *(int*)newProps = 1;
            if (indexInArchive != IntPtr.Zero) *(uint*)indexInArchive = uint.MaxValue;
            return HResult.S_OK;
        }

        public int GetProperty(uint index, uint propID, IntPtr value)
        {
            var it = _items[(int)index];
            switch (propID)
            {
                case PropId.Path: PropVariant.WriteString(value, it.ArchivePath); break;
                case PropId.IsDir: PropVariant.WriteBool(value, it.IsDir); break;
                case PropId.Size: PropVariant.WriteUInt64(value, (ulong)it.Size); break;
                case PropId.Attrib: PropVariant.WriteUInt32(value, (uint)it.Attributes & 0xFFFF); break;
                case PropId.MTime: PropVariant.WriteFileTime(value, it.MTime); break;
                case PropId.CTime: PropVariant.WriteFileTime(value, it.CTime); break;
                case PropId.ATime: PropVariant.WriteFileTime(value, it.ATime); break;
                case PropId.IsAnti: PropVariant.WriteBool(value, false); break;
                default: PropVariant.WriteEmpty(value); break;
            }
            return HResult.S_OK;
        }

        public int GetStream(uint index, out ISequentialInStream? inStream)
        {
            inStream = null;
            if (_cancel.IsCancellationRequested) return HResult.E_ABORT;
            var it = _items[(int)index];
            if (it.IsDir) return HResult.S_OK;
            _current = it.ArchivePath;
            FileStream fs;
            try
            {
                fs = new FileStream(it.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
            }
            catch (IOException)
            {
                try
                {
                    // 他のアプリが書き込み用に開いている (ログファイルなど)。読めるなら読む
                    fs = new FileStream(it.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
                }
                catch (Exception e)
                {
                    Error = $"ファイルを開けません: {it.FullPath} ({e.Message})";
                    Exception = e;
                    return HResult.E_FAIL;
                }
            }
            catch (Exception e)
            {
                Error = $"ファイルを開けません: {it.FullPath} ({e.Message})";
                Exception = e;
                return HResult.E_FAIL;
            }
            var w = new InStreamWrapper(fs, own: true, computeCrc: true);
            _open.Add((w, it));
            // 読み終わったものは閉じる (ファイル数が多いとハンドルが溜まるため)
            // (並列圧縮・無圧縮への切り替えで巻き戻されることがあるので、最近開いたものは残す)
            int keep = Math.Max(16, Environment.ProcessorCount * 2);
            if (_open.Count > keep + 64) FlushFinished(keepLast: keep);
            inStream = w;
            return HResult.S_OK;
        }

        public int SetOperationResult(int operationResult) => HResult.S_OK;

        public int CryptoGetTextPassword2(out int passwordIsDefined, out string? password)
        {
            passwordIsDefined = _password != null ? 1 : 0;
            password = _password ?? "";
            return HResult.S_OK;
        }

        public int CryptoGetTextPassword(out string? password)
        {
            password = _password ?? "";
            return HResult.S_OK;
        }

        private void FlushFinished(int keepLast)
        {
            int n = _open.Count - keepLast;
            for (int i = 0; i < n; i++)
            {
                var (w, it) = _open[i];
                if (!w.ReachedEnd) continue;
                Record(w, it);
            }
            _open.RemoveAll(x => x.w.Disposed);
        }

        private static void Record(InStreamWrapper w, Item it)
        {
            if (w.Disposed) return;
            it.Crc = w.Crc;
            it.ReadBytes = w.BytesRead;
            w.Dispose();
        }

        public void CloseAll()
        {
            foreach (var (w, it) in _open) Record(w, it);
            _open.Clear();
        }
    }
}
