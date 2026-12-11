using System.Diagnostics;
using VeriArc.Repair;
using VeriArc.SevenZip;

namespace VeriArc.Extraction;

/// <summary>アーカイブのテスト (展開して CRC を確認するが、ファイルには書き込まない)。</summary>
public static class ArchiveTester
{
    public static ExtractReport Test(string archivePath, Func<bool, string?>? passwordProvider, string? password = null,
                                     IProgress<ExtractProgress>? progress = null, CancellationToken cancel = default)
    {
        var sw = Stopwatch.StartNew();
        var report = new ExtractReport { ArchivePath = Path.GetFullPath(archivePath) };
        try
        {
            var resolved = VolumeNames.Resolve(archivePath);
            if (resolved.Note != null) report.Notes.Add(resolved.Note);
            int? cp = resolved.ConcatParts == null && ZipRepair.LooksLikeZip(resolved.OpenPath)
                ? ZipRepair.DetectNameCodePage(resolved.OpenPath, out _) : null;
            SevenZipArchive? arc = null;
            bool retry = false;
            for (int attempt = 0; arc == null; attempt++)
            {
                try
                {
                    bool r0 = retry;
                    arc = SevenZipArchive.Open(resolved.OpenPath, new OpenOptions
                    {
                        ZipCodePage = cp, Password = password, Cancel = cancel,
                        PasswordProvider = r => passwordProvider?.Invoke(r0 || r),
                    }, resolved.ConcatParts);
                }
                catch (ArchiveOpenException e) when (e.WrongPassword && passwordProvider != null && attempt < 4)
                {
                    password = null;
                    retry = true;
                }
            }
            using (arc)
            {
                report.FormatName = arc.Format.Name;
                if ((arc.ErrorFlags & ~ArchiveErrorFlags.IsNotArc) != 0)
                    report.RepairLog.Add("アーカイブの異常: " + ArchiveExtractor.DescribeFlags(arc.ErrorFlags & ~ArchiveErrorFlags.IsNotArc));
                if (arc.TailSize > 0) report.Notes.Add($"アーカイブの後ろに {arc.TailSize:N0} バイトの余分なデータがあります。");
                var sink = new TestSink(arc, progress) { Password = arc.Password ?? password, Provider = passwordProvider };
                int hr = arc.Extract(null, sink, true, cancel);
                if (hr != 0) report.RepairLog.Add($"7-Zip が途中で停止しました (0x{hr:X8})。");
                foreach (var e in arc.Entries)
                {
                    if (!sink.Results.TryGetValue(e.Index, out var r))
                    {
                        if (!e.IsDir) report.Failed.Add(new(e.Path, "確認できませんでした (途中で停止)"));
                        continue;
                    }
                    if (r is OperationResult.OK or OperationResult.DataAfterEnd)
                    {
                        if (e.IsDir) report.Directories++;
                        else { report.Files++; report.Bytes += (long)e.Size; }
                    }
                    else report.Failed.Add(new(e.Path, ArchiveExtractor.StagingSink.Describe(r, e.Encrypted)));
                }
            }
        }
        catch (OperationCanceledException) { report.Canceled = true; }
        catch (ArchiveOpenException e) { report.FatalError = e.Message; report.WrongPassword = e.WrongPassword; }
        catch (Exception e) { report.FatalError = e.Message; }
        report.Elapsed = sw.Elapsed;
        return report;
    }

    private sealed class TestSink(SevenZipArchive arc, IProgress<ExtractProgress>? progress) : IExtractSink
    {
        public Dictionary<int, OperationResult> Results { get; } = new();
        public string? Password { get; set; }
        public Func<bool, string?>? Provider { get; set; }
        private long _last;
        public Stream? OpenEntry(ArchiveEntry entry) => null;
        public void EntryDone(ArchiveEntry entry, OperationResult result, long written, uint crc, bool hadStream) => Results[entry.Index] = result;
        public void Progress(ulong completed, ulong total)
        {
            long now = Environment.TickCount64;
            if (now - _last < 80) return;
            _last = now;
            progress?.Report(new("テスト中", (long)completed, (long)total));
        }
        public string? GetPassword() => Password ??= Provider?.Invoke(false);
    }
}
