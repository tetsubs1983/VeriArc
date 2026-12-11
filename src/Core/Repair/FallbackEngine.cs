using System.IO.Hashing;
using System.Text;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace VeriArc.Repair;

/// <summary>
/// 7-Zip とは別実装の展開エンジン (SharpCompress)。7-Zip で失敗した項目をもう一度試すために使う。
/// 同じデータが本当に壊れていれば結果は同じだが、ヘッダーの解釈の違い・実装の不具合が原因の失敗は救えることがある。
/// </summary>
public static class FallbackEngine
{
    public sealed record Target(string ArchivePath, string OutputFile, ulong ExpectedSize, uint? ExpectedCrc);

    /// <summary>
    /// targets のうち展開に成功した項目のアーカイブ内パスを返す。成功の条件は、最後まで読めて、
    /// サイズと CRC (分かる場合) が一致すること。
    /// </summary>
    public static HashSet<string> TryExtract(IReadOnlyList<string> volumes, string? password, int? codePage,
                                             IReadOnlyList<Target> targets, CancellationToken cancel, Action<string>? log = null)
    {
        var ok = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (targets.Count == 0) return ok;
        var want = new Dictionary<string, Target>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in targets) want[Norm(t.ArchivePath)] = t;

        var opts = new ReaderOptions { Password = password, LeaveStreamOpen = false };
        if (codePage is int cp)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            opts.ArchiveEncoding = new ArchiveEncoding { Default = Encoding.GetEncoding(cp) };
        }

        try
        {
            using var archive = volumes.Count > 1
                ? ArchiveFactory.OpenArchive(volumes.Select(v => new FileInfo(v)).ToList(), opts)
                : ArchiveFactory.OpenArchive(new FileInfo(volumes[0]), opts);
            foreach (var entry in archive.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                if (entry.IsDirectory || entry.Key == null) continue;
                if (!want.TryGetValue(Norm(entry.Key), out var t)) continue;
                if (TryWrite(entry, t, cancel, log)) ok.Add(t.ArchivePath);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            log?.Invoke($"予備エンジン (SharpCompress) で開けませんでした: {e.Message}");
        }
        return ok;
    }

    private static bool TryWrite(IArchiveEntry entry, Target t, CancellationToken cancel, Action<string>? log)
    {
        string tmp = t.OutputFile + ".fallback.tmp";
        try
        {
            var crc = new Crc32();
            long total = 0;
            using (var src = entry.OpenEntryStream())
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                var buf = new byte[1 << 20];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    dst.Write(buf, 0, n);
                    crc.Append(buf.AsSpan(0, n));
                    total += n;
                }
            }
            if (t.ExpectedSize > 0 && (ulong)total != t.ExpectedSize)
                throw new InvalidDataException($"サイズが一致しません ({total:N0} / {t.ExpectedSize:N0} バイト)");
            if (t.ExpectedCrc is uint want && crc.GetCurrentHashAsUInt32() != want)
                throw new InvalidDataException("CRC が一致しません");
            File.Move(tmp, t.OutputFile, overwrite: true);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            log?.Invoke($"予備エンジンでも失敗: {t.ArchivePath} ({e.Message})");
            try { File.Delete(tmp); } catch { }
            return false;
        }
    }

    private static string Norm(string p) => p.Replace('/', '\\').TrimStart('\\');
}
