using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;

namespace VeriArc.Repair;

/// <summary>
/// ZIP の構造を直接読む処理。
///  - 中央ディレクトリ (末尾の目次) からファイル名の生バイトを読み、文字コード (UTF-8 / Shift_JIS) を判定する
///  - 目次が壊れている・途中で切れている ZIP を、各ファイルの先頭ヘッダー (ローカルヘッダー) を走査して作り直す
/// </summary>
public static class ZipRepair
{
    private const uint SigLocal = 0x04034b50, SigCentral = 0x02014b50, SigEocd = 0x06054b50,
        SigDescriptor = 0x08074b50, SigZip64Eocd = 0x06064b50, SigZip64Locator = 0x07064b50;

    private static readonly HashSet<ushort> KnownMethods = [0, 1, 6, 8, 9, 10, 12, 14, 18, 19, 20, 93, 95, 96, 97, 98, 99];

    static ZipRepair()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static bool LooksLikeZip(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> b = stackalloc byte[4];
            if (fs.Read(b) == 4 && BinaryPrimitives.ReadUInt32LittleEndian(b) is SigLocal or SigEocd or 0x30304b50) return true;
            return FindEocd(fs) >= 0;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ 文字コード判定

    /// <summary>
    /// ファイル名の文字コードを判定する。UTF-8 フラグの無い名前に非 ASCII 文字があるときだけ判定し、
    /// すべて正しい UTF-8 なら 65001、Shift_JIS として正しければ 932 を返す。判定不要なら null。
    /// </summary>
    public static int? DetectNameCodePage(string path, out string? description)
    {
        description = null;
        List<byte[]> names;
        try { names = ReadRawNames(path, 2000); }
        catch { return null; }
        var candidates = names.Where(n => n.Any(b => b >= 0x80)).ToList();
        if (candidates.Count == 0) return null;

        var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        if (candidates.All(n => IsValid(utf8, n)))
        {
            description = "ファイル名の文字コードを UTF-8 と判定しました。";
            return 65001;
        }
        var sjis = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        if (candidates.All(n => IsValid(sjis, n) && !LooksLikeMojibake(sjis.GetString(n))))
        {
            description = "ファイル名の文字コードを Shift_JIS と判定しました。";
            return 932;
        }
        // 中国語 (GBK)・韓国語 (EUC-KR) の順に試す
        foreach (int cp in new[] { 936, 949 })
        {
            var enc = Encoding.GetEncoding(cp, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            if (candidates.All(n => IsValid(enc, n)))
            {
                description = $"ファイル名の文字コードを {enc.WebName} と判定しました。";
                return cp;
            }
        }
        return null;
    }

    private static bool IsValid(Encoding enc, byte[] b)
    {
        try { enc.GetString(b); return true; }
        catch { return false; }
    }

    /// <summary>Shift_JIS として読めても半角カナばかりになるものは誤判定とみなす。</summary>
    private static bool LooksLikeMojibake(string s)
    {
        int kana = s.Count(c => c is >= '｡' and <= 'ﾟ');
        int nonAscii = s.Count(c => c >= 0x80);
        return nonAscii > 0 && kana * 2 > nonAscii;
    }

    /// <summary>UTF-8 フラグ (bit 11) が無い名前の生バイトを集める。目次が読めなければローカルヘッダーから。</summary>
    private static List<byte[]> ReadRawNames(string path, int limit)
    {
        var result = new List<byte[]>();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
        long eocd = FindEocd(fs);
        if (eocd >= 0)
        {
            var e = new byte[22];
            fs.Position = eocd;
            fs.ReadExactly(e);
            long cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(e.AsSpan(16));
            long cdSize = BinaryPrimitives.ReadUInt32LittleEndian(e.AsSpan(12));
            // 先頭に別データ (自己解凍部分) がある場合は、目次の位置がずれている
            long shift = eocd - cdSize - cdOffset;
            if (cdOffset == 0xFFFFFFFF || shift < 0) shift = 0;
            fs.Position = cdOffset + shift;
            var h = new byte[46];
            while (result.Count < limit && fs.Position + 46 <= fs.Length)
            {
                fs.ReadExactly(h);
                if (BinaryPrimitives.ReadUInt32LittleEndian(h) != SigCentral) break;
                ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(8));
                int nlen = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(28));
                int xlen = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(30));
                int clen = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(32));
                var name = new byte[nlen];
                fs.ReadExactly(name);
                fs.Position += xlen + clen;
                if ((flags & 0x800) == 0) result.Add(name);
            }
            if (result.Count > 0) return result;
        }
        // ローカルヘッダーから
        foreach (var entry in ScanLocalEntries(fs, CancellationToken.None, limit))
            if ((entry.Flags & 0x800) == 0) result.Add(entry.NameBytes);
        return result;
    }

    private static long FindEocd(Stream fs)
    {
        int tail = (int)Math.Min(fs.Length, 65557);
        if (tail < 22) return -1;
        var buf = new byte[tail];
        fs.Position = fs.Length - tail;
        fs.ReadExactly(buf);
        for (int i = tail - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(i)) == SigEocd)
            {
                int commentLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(i + 20));
                if (i + 22 + commentLen <= tail) return fs.Length - tail + i;
            }
        }
        return -1;
    }

    // ------------------------------------------------------------------ 走査

    public sealed class LocalEntry
    {
        public long Offset;            // ローカルヘッダーの位置
        public long DataStart;
        public long DataEnd;           // 圧縮データの終わり (記述子を含まない)
        public int DescriptorLength;   // データの後ろの記述子 (データ記述子) のバイト数
        public ushort VersionNeeded, Flags, Method, Time, Date;
        public uint Crc;
        public long CompressedSize, UncompressedSize;
        public byte[] NameBytes = [];
        public byte[] Extra = [];
        public bool Truncated;         // ファイルが途中で切れている
        public bool SizeGuessed;       // 終わりの位置を推定した
        public string Name => Encoding.UTF8.GetString(NameBytes);
    }

    /// <summary>ファイル全体から ZIP の各種シグネチャの位置を集める。</summary>
    private static (List<long> local, List<long> central, List<long> descriptor) FindSignatures(Stream fs, CancellationToken cancel)
    {
        var local = new List<long>();
        var central = new List<long>();
        var desc = new List<long>();
        const int Chunk = 4 << 20;
        var buf = new byte[Chunk + 3];
        long basePos = 0;
        int carry = 0;
        fs.Position = 0;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            int n = fs.Read(buf, carry, Chunk);
            if (n <= 0) break;
            int len = carry + n;
            var span = buf.AsSpan(0, len);
            int i = 0;
            while (true)
            {
                int k = span[i..].IndexOf("PK"u8);
                if (k < 0) break;
                int p = i + k;
                if (p + 4 > len) break;
                byte c = span[p + 2], d = span[p + 3];
                long abs = basePos + p;
                if (c == 3 && d == 4) local.Add(abs);
                else if (c == 1 && d == 2) central.Add(abs);
                else if (c == 7 && d == 8) desc.Add(abs);
                i = p + 1;
            }
            // 境界をまたぐシグネチャのために末尾 3 バイトを次へ持ち越す
            carry = Math.Min(3, len);
            Buffer.BlockCopy(buf, len - carry, buf, 0, carry);
            basePos += len - carry;
        }
        return (local, central, desc);
    }

    public static IEnumerable<LocalEntry> ScanLocalEntries(Stream fs, CancellationToken cancel, int limit = int.MaxValue)
    {
        var (locals, centrals, descs) = FindSignatures(fs, cancel);
        // 「次のヘッダー」の候補 (データの終わりを推定するため)
        var boundaries = locals.Concat(centrals).Order().ToList();
        long fileLen = fs.Length;
        long skipUntil = -1;
        int count = 0;
        var h = new byte[30];

        foreach (long off in locals)
        {
            cancel.ThrowIfCancellationRequested();
            if (off < skipUntil) continue;   // 前のファイルのデータの中 (無圧縮で格納された ZIP の中身など)
            if (off + 30 > fileLen) break;
            fs.Position = off;
            fs.ReadExactly(h);
            var e = new LocalEntry
            {
                Offset = off,
                VersionNeeded = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(4)),
                Flags = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(6)),
                Method = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(8)),
                Time = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(10)),
                Date = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(12)),
                Crc = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(14)),
                CompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(18)),
                UncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(22)),
            };
            int nlen = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(26));
            int xlen = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(28));
            if (nlen == 0 || nlen > 4096 || !KnownMethods.Contains(e.Method) || e.VersionNeeded > 100) continue;
            if (off + 30 + nlen + xlen > fileLen) continue;
            e.NameBytes = new byte[nlen];
            fs.ReadExactly(e.NameBytes);
            if (e.NameBytes.Contains((byte)0)) continue;
            e.Extra = new byte[xlen];
            fs.ReadExactly(e.Extra);
            e.DataStart = off + 30 + nlen + xlen;
            ApplyZip64(e);

            bool hasDescriptor = (e.Flags & 8) != 0;
            bool isDir = e.NameBytes[^1] == '/' || e.NameBytes[^1] == '\\';
            if (!hasDescriptor || (e.CompressedSize > 0 && e.CompressedSize != 0xFFFFFFFF))
            {
                e.DataEnd = e.DataStart + e.CompressedSize;
                if (hasDescriptor) e.DescriptorLength = DescriptorLengthAt(fs, e.DataEnd, fileLen);
            }
            else if (!FindDescriptor(fs, e, descs, boundaries, fileLen))
            {
                // 記述子が見つからない → 次のヘッダーの直前までをデータとみなす
                int bi = boundaries.BinarySearch(e.DataStart);
                if (bi < 0) bi = ~bi;
                e.DataEnd = bi < boundaries.Count ? boundaries[bi] : fileLen;
                e.CompressedSize = e.DataEnd - e.DataStart;
                e.SizeGuessed = !isDir || e.CompressedSize > 0;
                if (isDir) e.SizeGuessed = false;
                if (e.SizeGuessed) RecomputeFromData(fs, e);
            }
            if (e.DataEnd > fileLen)
            {
                e.Truncated = true;
                e.DataEnd = fileLen;
                e.DescriptorLength = 0;
            }
            skipUntil = e.SizeGuessed ? e.DataStart : e.DataEnd;
            yield return e;
            if (++count >= limit) yield break;
        }
    }

    private static void ApplyZip64(LocalEntry e)
    {
        var x = e.Extra.AsSpan();
        for (int i = 0; i + 4 <= x.Length;)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(x[i..]);
            ushort sz = BinaryPrimitives.ReadUInt16LittleEndian(x[(i + 2)..]);
            if (i + 4 + sz > x.Length) break;
            if (id == 0x0001)
            {
                var d = x.Slice(i + 4, sz);
                int p = 0;
                if (e.UncompressedSize == 0xFFFFFFFF && p + 8 <= d.Length) { e.UncompressedSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(d[p..]); p += 8; }
                if (e.CompressedSize == 0xFFFFFFFF && p + 8 <= d.Length) { e.CompressedSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(d[p..]); }
            }
            i += 4 + sz;
        }
    }

    private static int DescriptorLengthAt(Stream fs, long pos, long fileLen)
    {
        if (pos + 4 > fileLen) return 0;
        Span<byte> b = stackalloc byte[4];
        fs.Position = pos;
        fs.ReadExactly(b);
        bool sig = BinaryPrimitives.ReadUInt32LittleEndian(b) == SigDescriptor;
        // 次がヘッダーなら記述子の長さが確定する。分からなければ署名付き 16 バイト / 無し 12 バイト
        foreach (int len in sig ? new[] { 16, 24 } : new[] { 12, 20 })
        {
            if (pos + len + 4 > fileLen) continue;
            fs.Position = pos + len;
            fs.ReadExactly(b);
            uint s = BinaryPrimitives.ReadUInt32LittleEndian(b);
            if (s is SigLocal or SigCentral or SigEocd or SigZip64Eocd) return len;
        }
        return Math.Min(sig ? 16 : 12, (int)Math.Max(0, fileLen - pos));
    }

    /// <summary>データ記述子 (PK\7\8 + crc + 圧縮後サイズ + 元サイズ) を、サイズが一致する位置で探す。</summary>
    private static bool FindDescriptor(Stream fs, LocalEntry e, List<long> descs, List<long> boundaries, long fileLen)
    {
        var b = new byte[24];
        int di = descs.BinarySearch(e.DataStart);
        if (di < 0) di = ~di;
        for (; di < descs.Count; di++)
        {
            long p = descs[di];
            if (p + 16 > fileLen) break;
            fs.Position = p;
            int n = fs.Read(b, 0, 24);
            long dist = p - e.DataStart;
            if (BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8)) == dist)
            {
                e.Crc = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4));
                e.CompressedSize = dist;
                e.UncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(12));
                e.DataEnd = p;
                e.DescriptorLength = 16;
                return true;
            }
            if (n >= 24 && (long)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(8)) == dist)
            {
                e.Crc = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4));
                e.CompressedSize = dist;
                e.UncompressedSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(16));
                e.DataEnd = p;
                e.DescriptorLength = 24;
                return true;
            }
        }
        // 署名なしの記述子 (次のヘッダーの直前 12 バイト)
        int bi = boundaries.BinarySearch(e.DataStart + 12);
        if (bi < 0) bi = ~bi;
        for (; bi < boundaries.Count; bi++)
        {
            long q = boundaries[bi];
            long p = q - 12;
            fs.Position = p;
            fs.ReadExactly(b.AsSpan(0, 12));
            long dist = p - e.DataStart;
            if (BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4)) == dist)
            {
                e.Crc = BinaryPrimitives.ReadUInt32LittleEndian(b);
                e.CompressedSize = dist;
                e.UncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8));
                e.DataEnd = p;
                e.DescriptorLength = 12;
                return true;
            }
        }
        return false;
    }

    /// <summary>サイズや CRC が分からない項目について、無圧縮・Deflate なら実際に展開して求める。</summary>
    private static void RecomputeFromData(Stream fs, LocalEntry e)
    {
        if ((e.Flags & 1) != 0) return;   // 暗号化されていると計算できない
        try
        {
            var sub = new SubReadStream(fs, e.DataStart, e.DataEnd - e.DataStart);
            var crc = new Crc32();
            long total = 0;
            var buf = new byte[1 << 16];
            if (e.Method == 0)
            {
                int n;
                while ((n = sub.Read(buf)) > 0) { crc.Append(buf.AsSpan(0, n)); total += n; }
            }
            else if (e.Method == 8)
            {
                using var inflate = new DeflateStream(sub, CompressionMode.Decompress, leaveOpen: true);
                int n;
                while ((n = inflate.Read(buf)) > 0) { crc.Append(buf.AsSpan(0, n)); total += n; }
            }
            else return;
            e.Crc = crc.GetCurrentHashAsUInt32();
            e.UncompressedSize = total;
        }
        catch
        {
            // データが壊れている。展開時に CRC エラーとして報告される
        }
    }

    // ------------------------------------------------------------------ 再構築

    public sealed class RebuildResult
    {
        public int Entries;
        public int Truncated;
        public int Guessed;
        public bool HadCentralDirectory;
        public List<string> Notes { get; } = new();
    }

    /// <summary>
    /// ローカルヘッダーを走査して、目次 (中央ディレクトリ) を作り直した ZIP を <paramref name="output"/> に書き出す。
    /// 各ファイルのデータは元のバイト列をそのまま写す (暗号化された項目もそのまま)。
    /// </summary>
    public static RebuildResult Rebuild(string input, string output, CancellationToken cancel = default)
    {
        var result = new RebuildResult();
        using var src = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 20);
        result.HadCentralDirectory = FindEocd(src) >= 0;
        var entries = ScanLocalEntries(src, cancel).ToList();
        if (entries.Count == 0) throw new InvalidDataException("ZIP のファイルヘッダーが 1 つも見つかりませんでした。");

        using var dst = new FileStream(output, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        var newOffsets = new long[entries.Count];
        var buf = new byte[1 << 20];
        for (int i = 0; i < entries.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var e = entries[i];
            newOffsets[i] = dst.Position;
            long len = e.DataEnd + e.DescriptorLength - e.Offset;
            src.Position = e.Offset;
            while (len > 0)
            {
                int n = src.Read(buf, 0, (int)Math.Min(buf.Length, len));
                if (n <= 0) break;
                dst.Write(buf, 0, n);
                len -= n;
            }
            if (e.Truncated)
            {
                result.Truncated++;
                e.CompressedSize = e.DataEnd - e.DataStart;
            }
            if (e.SizeGuessed) result.Guessed++;
        }

        long cdStart = dst.Position;
        for (int i = 0; i < entries.Count; i++) WriteCentral(dst, entries[i], newOffsets[i]);
        long cdEnd = dst.Position;
        WriteEnd(dst, entries.Count, cdStart, cdEnd - cdStart);
        result.Entries = entries.Count;
        if (!result.HadCentralDirectory) result.Notes.Add("目次 (中央ディレクトリ) が見つからなかったため、ファイルのヘッダーから作り直しました。");
        if (result.Truncated > 0) result.Notes.Add($"{result.Truncated} 個のファイルはアーカイブが途中で切れているため、一部しか残っていません。");
        if (result.Guessed > 0) result.Notes.Add($"{result.Guessed} 個のファイルはサイズ情報が無いため、データの範囲を推定しました。");
        return result;
    }

    private static void WriteCentral(Stream s, LocalEntry e, long offset)
    {
        bool zip64 = e.CompressedSize >= 0xFFFFFFFF || e.UncompressedSize >= 0xFFFFFFFF || offset >= 0xFFFFFFFF;
        // 元の拡張フィールドから ZIP64 (0x0001) を除き、必要なら作り直す
        var extra = new MemoryStream();
        var x = e.Extra.AsSpan();
        for (int i = 0; i + 4 <= x.Length;)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(x[i..]);
            ushort sz = BinaryPrimitives.ReadUInt16LittleEndian(x[(i + 2)..]);
            if (i + 4 + sz > x.Length) break;
            if (id != 0x0001) extra.Write(x.Slice(i, 4 + sz));
            i += 4 + sz;
        }
        if (zip64)
        {
            Span<byte> z = stackalloc byte[28];
            BinaryPrimitives.WriteUInt16LittleEndian(z, 0x0001);
            BinaryPrimitives.WriteUInt16LittleEndian(z[2..], 24);
            BinaryPrimitives.WriteUInt64LittleEndian(z[4..], (ulong)e.UncompressedSize);
            BinaryPrimitives.WriteUInt64LittleEndian(z[12..], (ulong)e.CompressedSize);
            BinaryPrimitives.WriteUInt64LittleEndian(z[20..], (ulong)offset);
            extra.Write(z);
        }
        var ex = extra.ToArray();
        Span<byte> h = stackalloc byte[46];
        h.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(h, SigCentral);
        BinaryPrimitives.WriteUInt16LittleEndian(h[4..], (ushort)Math.Max(e.VersionNeeded, zip64 ? (ushort)45 : (ushort)20));
        BinaryPrimitives.WriteUInt16LittleEndian(h[6..], (ushort)Math.Max(e.VersionNeeded, zip64 ? (ushort)45 : (ushort)20));
        BinaryPrimitives.WriteUInt16LittleEndian(h[8..], e.Flags);
        BinaryPrimitives.WriteUInt16LittleEndian(h[10..], e.Method);
        BinaryPrimitives.WriteUInt16LittleEndian(h[12..], e.Time);
        BinaryPrimitives.WriteUInt16LittleEndian(h[14..], e.Date);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], e.Crc);
        BinaryPrimitives.WriteUInt32LittleEndian(h[20..], zip64 ? 0xFFFFFFFF : (uint)e.CompressedSize);
        BinaryPrimitives.WriteUInt32LittleEndian(h[24..], zip64 ? 0xFFFFFFFF : (uint)e.UncompressedSize);
        BinaryPrimitives.WriteUInt16LittleEndian(h[28..], (ushort)e.NameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(h[30..], (ushort)ex.Length);
        bool isDir = e.NameBytes[^1] == '/' || e.NameBytes[^1] == '\\';
        BinaryPrimitives.WriteUInt32LittleEndian(h[38..], isDir ? 0x10u : 0x20u);
        BinaryPrimitives.WriteUInt32LittleEndian(h[42..], zip64 ? 0xFFFFFFFF : (uint)offset);
        s.Write(h);
        s.Write(e.NameBytes);
        s.Write(ex);
    }

    private static void WriteEnd(Stream s, int count, long cdStart, long cdSize)
    {
        bool zip64 = count >= 0xFFFF || cdStart >= 0xFFFFFFFF || cdSize >= 0xFFFFFFFF;
        if (zip64)
        {
            long z64Pos = s.Position;
            Span<byte> z = stackalloc byte[56];
            z.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(z, SigZip64Eocd);
            BinaryPrimitives.WriteUInt64LittleEndian(z[4..], 44);
            BinaryPrimitives.WriteUInt16LittleEndian(z[12..], 45);
            BinaryPrimitives.WriteUInt16LittleEndian(z[14..], 45);
            BinaryPrimitives.WriteUInt64LittleEndian(z[24..], (ulong)count);
            BinaryPrimitives.WriteUInt64LittleEndian(z[32..], (ulong)count);
            BinaryPrimitives.WriteUInt64LittleEndian(z[40..], (ulong)cdSize);
            BinaryPrimitives.WriteUInt64LittleEndian(z[48..], (ulong)cdStart);
            s.Write(z);
            Span<byte> l = stackalloc byte[20];
            l.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(l, SigZip64Locator);
            BinaryPrimitives.WriteUInt64LittleEndian(l[8..], (ulong)z64Pos);
            BinaryPrimitives.WriteUInt32LittleEndian(l[16..], 1);
            s.Write(l);
        }
        Span<byte> e = stackalloc byte[22];
        e.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(e, SigEocd);
        ushort c16 = (ushort)Math.Min(count, 0xFFFF);
        BinaryPrimitives.WriteUInt16LittleEndian(e[8..], c16);
        BinaryPrimitives.WriteUInt16LittleEndian(e[10..], c16);
        BinaryPrimitives.WriteUInt32LittleEndian(e[12..], (uint)Math.Min(cdSize, 0xFFFFFFFF));
        BinaryPrimitives.WriteUInt32LittleEndian(e[16..], (uint)Math.Min(cdStart, 0xFFFFFFFF));
        s.Write(e);
    }

    /// <summary>元のストリームの一部分だけを読むストリーム。</summary>
    private sealed class SubReadStream(Stream inner, long start, long length) : Stream
    {
        private long _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            long remain = length - _pos;
            if (remain <= 0) return 0;
            if (buffer.Length > remain) buffer = buffer[..(int)remain];
            inner.Position = start + _pos;
            int n = inner.Read(buffer);
            _pos += n;
            return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
