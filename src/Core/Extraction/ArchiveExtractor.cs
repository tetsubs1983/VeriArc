using System.Diagnostics;
using VeriArc.Repair;
using VeriArc.SevenZip;

namespace VeriArc.Extraction;

/// <summary>
/// 解凍の本体。
///  1. 分割ファイルの先頭を探し、ZIP ならファイル名の文字コードを判定して開く
///  2. 中身の最上位を見て、フォルダを作るかどうかを決める (スマート解凍)
///  3. 解凍先と同じドライブの隠し一時フォルダへ展開し、項目ごとに CRC とサイズを確認する
///  4. 失敗した項目は 予備エンジン → ZIP 構造の再構築 の順で取り出し直す
///  5. 最後に一時フォルダから本来の場所へ移す (途中で止まっても中途半端なファイルが散らからない)
/// 7z.dll の COM オブジェクトを扱うため、MTA のスレッド (Task.Run など) から呼ぶこと。
/// </summary>
public static class ArchiveExtractor
{
    private static readonly HashSet<string> SingleStreamFormats = new(StringComparer.OrdinalIgnoreCase)
        { "gzip", "bzip2", "xz", "zstd", "lzma", "lzma86", "Z", "lzip", "lz4", "brotli", "lizard", "SharpCompress.GZip" };

    public static ExtractReport Extract(string archivePath, string destDir, ExtractOptions opt,
                                        IProgress<ExtractProgress>? progress = null, CancellationToken cancel = default)
    {
        var sw = Stopwatch.StartNew();
        var report = new ExtractReport { ArchivePath = Path.GetFullPath(archivePath), DestinationDir = Path.GetFullPath(destDir) };
        var temps = new List<string>();
        try
        {
            Run(report, opt, progress, cancel, temps);
        }
        catch (OperationCanceledException) { report.Canceled = true; }
        catch (ArchiveOpenException e)
        {
            report.FatalError = e.Message;
            report.WrongPassword = e.WrongPassword;
        }
        catch (Exception e) { report.FatalError = e.Message; }
        finally
        {
            foreach (var t in temps) ForceDelete(t);
        }
        report.Elapsed = sw.Elapsed;
        return report;
    }

    private static void Run(ExtractReport report, ExtractOptions opt, IProgress<ExtractProgress>? progress,
                            CancellationToken cancel, List<string> temps)
    {
        string destDir = report.DestinationDir;
        progress?.Report(new("アーカイブを開いています", 0, 0));

        // ---- 1. 開く
        var resolved = VolumeNames.Resolve(report.ArchivePath);
        if (resolved.Note != null) report.Notes.Add(resolved.Note);
        string openPath = resolved.OpenPath;
        if (!File.Exists(openPath)) throw new FileNotFoundException($"ファイルが見つかりません: {openPath}");

        int? codePage = opt.ForceCodePage;
        if (codePage == null && opt.DetectEncoding && resolved.ConcatParts == null && ZipRepair.LooksLikeZip(openPath))
        {
            codePage = ZipRepair.DetectNameCodePage(openPath, out var desc);
            if (desc != null) report.Notes.Add(desc);
        }

        Directory.CreateDirectory(destDir);
        string? password = opt.Password;
        IArchiveSource source = OpenSource(report, opt, openPath, resolved.ConcatParts, codePage, ref password, cancel, temps, destDir);
        using var _ = source;
        report.FormatName ??= source.FormatName;
        report.SourceFiles.AddRange(resolved.ConcatParts ?? (source.Volumes.Count > 0 && !source.Volumes[0].Contains(".veriarc-repair-") ? source.Volumes : [openPath]));
        if (source is SevenZipSource sz) DescribeArchiveState(report, sz.Archive);

        // ---- 2. 何をどこへ置くか決める
        var plan = BuildPlan(report, source.Entries, opt, out var mapper);
        if (mapper.Renamed.Count > 0)
        {
            report.Notes.Add($"Windows で使えない名前・重複する名前を {mapper.Renamed.Count} 個変更しました。");
            foreach (var (from, to) in mapper.Renamed.Take(20)) report.Notes.Add($"  {from} → {to}");
        }
        if (plan.Count == 0)
        {
            report.Notes.Add("解凍する項目がありません。");
            return;
        }

        string baseName = PathMapper.SanitizeComponent(opt.BaseNameOverride ?? VolumeNames.BaseName(report.ArchivePath));
        var tops = plan.Values.Select(r => r.Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool topIsDir = tops.Count == 1 && plan.Any(kv => source.Entries[kv.Key].IsDir && kv.Value.Equals(tops[0], StringComparison.OrdinalIgnoreCase)
                                                        || kv.Value.StartsWith(tops[0] + "\\", StringComparison.OrdinalIgnoreCase));
        bool useSubfolder = opt.Mode switch
        {
            ExtractMode.Subfolder => true,
            ExtractMode.Here => false,
            _ => tops.Count > 1 || (!topIsDir && !opt.SingleFileWithoutFolder),
        };

        CheckFreeSpace(destDir, plan.Keys.Sum(i => source.Entries[i].IsDir ? 0 : (long)source.Entries[i].Size));

        // ---- 3. 一時フォルダへ展開
        string staging = Path.Combine(destDir, $".veriarc-{Guid.NewGuid():N}"[..20] + ".tmp");
        temps.Add(staging);
        var di = Directory.CreateDirectory(staging);
        try { di.Attributes |= FileAttributes.Hidden; } catch { }

        var sink = new StagingSink(staging, plan, opt, progress, cancel);
        sink.PasswordProvider = () =>
        {
            password ??= opt.PasswordProvider?.Invoke(false);
            return password;
        };
        for (int attempt = 0; ; attempt++)
        {
            sink.Reset();
            source.Password = password;
            int hr = source.Extract(plan.Keys.ToList(), sink, cancel);
            if (hr != 0 && hr != HResult.E_ABORT) report.RepairLog.Add($"{source.EngineName} が途中で停止しました (0x{hr:X8})。残りの項目は修復処理で取り出しを試みます。");
            if (sink.LooksLikeWrongPassword && opt.PasswordProvider != null && attempt < 4)
            {
                password = opt.PasswordProvider(true);
                if (password == null) throw new OperationCanceledException();
                ClearDirectory(staging);
                continue;
            }
            if (sink.LooksLikeWrongPassword) report.WrongPassword = true;
            break;
        }
        password = source.Password ?? password;

        // 結果が届かなかった項目 (アーカイブの途中で止まった)
        foreach (var idx in plan.Keys)
            if (!sink.States.ContainsKey(idx))
                sink.States[idx] = new EntryState(false, "処理されませんでした (アーカイブが途中で切れているか、前の項目の破損で止まりました)");

        // ---- 4. 修復
        var failed = sink.States.Where(kv => !kv.Value.Ok && !source.Entries[kv.Key].IsDir).Select(kv => kv.Key).ToList();
        if (failed.Count > 0 && opt.Repair && !report.WrongPassword)
            RepairFailed(report, source, failed, plan, staging, sink, password, codePage, openPath, resolved.ConcatParts, opt, progress, cancel, temps);

        foreach (var (idx, st) in sink.States.OrderBy(kv => source.Entries[kv.Key].Path, StringComparer.OrdinalIgnoreCase))
        {
            var e = source.Entries[idx];
            if (st.Ok)
            {
                if (st.RecoveredBy != null) report.Recovered.Add(new(e.Path, st.RecoveredBy));
                if (e.IsDir) report.Directories++;
                else { report.Files++; report.Bytes += (long)e.Size; }
                continue;
            }
            string full = Path.Combine(staging, plan[idx]);
            string reason = st.Reason ?? "失敗";
            if (opt.KeepBrokenFiles && File.Exists(full) && new FileInfo(full).Length > 0)
                reason += " — 取り出せた部分だけ保存しました";
            else
            {
                try { if (File.Exists(full)) { File.SetAttributes(full, FileAttributes.Normal); File.Delete(full); } } catch { }
            }
            report.Failed.Add(new(e.Path, reason));
        }

        // ---- .tar.gz などは中の tar を続けて解凍
        if (opt.ExtractInnerTar && plan.Count == 1 && report.Failed.Count == 0 && SingleStreamFormats.Contains(source.FormatName)
            && plan.Values.First().EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
        {
            string innerTar = Path.Combine(staging, plan.Values.First());
            var innerOpt = Clone(opt);
            innerOpt.BaseNameOverride = opt.BaseNameOverride ?? VolumeNames.BaseName(report.ArchivePath);
            innerOpt.Password = password;
            innerOpt.OnlyPaths = null;
            innerOpt.StripPrefix = null;
            var inner = Extract(innerTar, destDir, innerOpt, progress, cancel);
            report.Files = 0; report.Bytes = 0;
            report.Merge(inner);
            if (inner.Canceled) throw new OperationCanceledException();
            return;
        }

        // ディレクトリの日時は中身を書き終えてから設定する (書き込むと更新されるため)
        if (opt.RestoreTimestamps)
        {
            foreach (var (idx, rel) in plan.Where(kv => source.Entries[kv.Key].IsDir).OrderByDescending(kv => kv.Value.Length))
            {
                var e = source.Entries[idx];
                if (e.MTime is DateTime mt) { try { Directory.SetLastWriteTimeUtc(Path.Combine(staging, rel), mt); } catch { } }
            }
        }

        // ---- 5. 本来の場所へ移す
        progress?.Report(new("仕上げ中", 1, 1));
        cancel.ThrowIfCancellationRequested();
        if (useSubfolder)
        {
            string target = Path.Combine(destDir, baseName);
            if (Directory.Exists(target) || File.Exists(target))
            {
                if (opt.Conflict == ConflictPolicy.Rename) target = UniquePath(target, isDir: true);
            }
            if (!Directory.Exists(target))
            {
                Directory.Move(staging, target);
                temps.Remove(staging);
                try { new DirectoryInfo(target).Attributes &= ~FileAttributes.Hidden; } catch { }
            }
            else MergeMove(staging, target, opt.Conflict, report);
            report.CreatedFolder = target;
            report.Outputs.Add(target);
        }
        else
        {
            foreach (var item in Directory.EnumerateFileSystemEntries(staging).ToList())
            {
                string name = Path.GetFileName(item);
                string target = Path.Combine(destDir, name);
                bool isDir = Directory.Exists(item);
                bool exists = File.Exists(target) || Directory.Exists(target);
                if (exists && opt.Conflict == ConflictPolicy.Rename)
                {
                    target = UniquePath(target, isDir);
                    exists = false;
                }
                if (!exists)
                {
                    if (isDir) Directory.Move(item, target); else File.Move(item, target);
                }
                else if (isDir) MergeMove(item, target, opt.Conflict, report);
                else if (opt.Conflict == ConflictPolicy.Overwrite) ReplaceFile(item, target);
                else { report.Skipped.Add(new(name, "同じ名前のファイルが既にあるため解凍しませんでした")); continue; }
                report.Outputs.Add(target);
            }
            if (report.Outputs.Count == 1 && Directory.Exists(report.Outputs[0]) && tops.Count == 1 && topIsDir)
                report.CreatedFolder = report.Outputs[0];
        }
    }

    // ------------------------------------------------------------------ 開く

    private static IArchiveSource OpenSource(ExtractReport report, ExtractOptions opt, string openPath, IReadOnlyList<string>? parts,
                                             int? codePage, ref string? password, CancellationToken cancel, List<string> temps, string destDir)
    {
        bool retry = false;
        string? repairedZip = null;
        Exception? lastError = null;
        string currentPath = openPath;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            bool askedRetry = retry;
            var oo = new OpenOptions
            {
                ZipCodePage = codePage,
                Password = password,
                PasswordProvider = r => opt.PasswordProvider?.Invoke(askedRetry || r),
                Cancel = cancel,
            };
            try
            {
                var arc = SevenZipArchive.Open(currentPath, oo, repairedZip == null ? parts : null);
                password = arc.Password ?? password;
                if (repairedZip != null) report.FormatName = "zip (修復)";
                return new SevenZipSource(arc);
            }
            catch (ArchiveOpenException e) when (e.WrongPassword && opt.PasswordProvider != null && attempt < 5)
            {
                password = null;
                retry = true;
                lastError = e;
            }
            catch (ArchiveOpenException e) when (e.NotAnArchive && opt.Repair && repairedZip == null && parts == null && ZipRepair.LooksLikeZip(openPath))
            {
                // ZIP の目次が壊れている → ローカルヘッダーから作り直して開き直す
                repairedZip = Path.Combine(destDir, $".veriarc-repair-{Guid.NewGuid():N}"[..28] + ".zip");
                temps.Add(repairedZip);
                var rr = ZipRepair.Rebuild(openPath, repairedZip, cancel);
                report.RepairLog.Add($"7-Zip で開けなかったため、ZIP の構造を作り直しました ({rr.Entries} 個のファイルを検出)。");
                report.RepairLog.AddRange(rr.Notes);
                currentPath = repairedZip;
                lastError = e;
            }
            catch (ArchiveOpenException e)
            {
                lastError = e;
                break;
            }
        }

        if (lastError is ArchiveOpenException { WrongPassword: true } wp) throw wp;

        // 予備エンジンで開けるか試す
        if (opt.Repair)
        {
            try
            {
                var src = new SharpCompressSource(parts ?? [openPath], password, codePage);
                report.RepairLog.Add($"7-Zip で開けなかったため、予備エンジン (SharpCompress) で開きました。");
                return src;
            }
            catch (Exception e)
            {
                report.RepairLog.Add($"予備エンジン (SharpCompress) でも開けませんでした: {e.Message}");
            }
        }
        throw lastError ?? new ArchiveOpenException("アーカイブを開けませんでした。", notAnArchive: true);
    }

    private static void DescribeArchiveState(ExtractReport report, SevenZipArchive a)
    {
        if (a.Volumes.Count > 1) report.Notes.Add($"{a.Volumes.Count} 個の分割ファイルから読み込みました。");
        if (a.HeadersEncrypted) report.Notes.Add("ファイル名まで暗号化されたアーカイブです。");
        if (a.StartOffset > 0) report.Notes.Add($"アーカイブの前に {a.StartOffset:N0} バイトの別データ (自己解凍部分など) があります。");
        if (a.TailSize > 0) report.Notes.Add($"アーカイブの後ろに {a.TailSize:N0} バイトの余分なデータがあります (無視しました)。");
        var f = a.ErrorFlags & ~ArchiveErrorFlags.IsNotArc;
        if (f != ArchiveErrorFlags.None) report.RepairLog.Add("アーカイブの異常: " + DescribeFlags(f));
        if (a.WarningFlags != ArchiveErrorFlags.None) report.Notes.Add("警告: " + DescribeFlags(a.WarningFlags));
        if (!string.IsNullOrEmpty(a.ErrorMessage)) report.RepairLog.Add(a.ErrorMessage!);
    }

    public static string DescribeFlags(ArchiveErrorFlags f)
    {
        var list = new List<string>();
        if (f.HasFlag(ArchiveErrorFlags.HeadersError)) list.Add("ヘッダーが壊れています");
        if (f.HasFlag(ArchiveErrorFlags.EncryptedHeadersError)) list.Add("暗号化されたヘッダーを読めません (パスワード違いの可能性)");
        if (f.HasFlag(ArchiveErrorFlags.UnavailableStart)) list.Add("先頭部分がありません (分割ファイルの 1 つ目が無い可能性)");
        if (f.HasFlag(ArchiveErrorFlags.UnconfirmedStart)) list.Add("先頭部分を確認できません");
        if (f.HasFlag(ArchiveErrorFlags.UnexpectedEnd)) list.Add("途中で切れています (ダウンロード未完了・分割ファイル不足の可能性)");
        if (f.HasFlag(ArchiveErrorFlags.DataAfterEnd)) list.Add("終わりの後ろに余分なデータがあります");
        if (f.HasFlag(ArchiveErrorFlags.UnsupportedMethod)) list.Add("未対応の圧縮方式が含まれています");
        if (f.HasFlag(ArchiveErrorFlags.UnsupportedFeature)) list.Add("未対応の機能が使われています");
        if (f.HasFlag(ArchiveErrorFlags.DataError)) list.Add("データエラー");
        if (f.HasFlag(ArchiveErrorFlags.CrcError)) list.Add("CRC エラー");
        return list.Count > 0 ? string.Join("、", list) : $"0x{(uint)f:X}";
    }

    // ------------------------------------------------------------------ 計画

    private static Dictionary<int, string> BuildPlan(ExtractReport report, List<ArchiveEntry> entries, ExtractOptions opt, out PathMapper mapper)
    {
        mapper = new PathMapper();
        var plan = new Dictionary<int, string>();
        int junk = 0;
        string? strip = opt.StripPrefix?.Replace('/', '\\').Trim('\\');
        var only = opt.OnlyPaths?.Select(p => p.Replace('/', '\\').Trim('\\')).ToList();

        // ディレクトリを先に対応付けると、同じ名前のファイルとディレクトリが衝突したときにディレクトリ側が元の名前を保てる
        foreach (var e in entries.OrderBy(e => e.IsDir ? 0 : 1).ThenBy(e => e.Index))
        {
            if (e.IsAnti || e.IsAltStream) continue;
            if (opt.SkipMacJunk && PathMapper.IsMacJunk(e.Path)) { junk++; continue; }
            string path = e.Path;
            if (only != null && !only.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase) || path.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (e.IsSymLink)
            {
                report.Skipped.Add(new(e.Path, "シンボリックリンクは安全のため作成しません"));
                continue;
            }
            if (strip is { Length: > 0 })
            {
                if (path.StartsWith(strip + "\\", StringComparison.OrdinalIgnoreCase)) path = path[(strip.Length + 1)..];
                else if (path.Equals(strip, StringComparison.OrdinalIgnoreCase)) continue;
            }
            var rel = mapper.Map(path);
            if (rel == null) continue;
            plan[e.Index] = rel;
        }
        if (junk > 0) report.Notes.Add($"Mac が作る不要なファイル (__MACOSX, .DS_Store) を {junk} 個除外しました。");
        return plan;
    }

    private static void CheckFreeSpace(string dir, long needed)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(dir));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return;
            var drive = new DriveInfo(root);
            if (drive.AvailableFreeSpace < needed + (16L << 20))
                throw new IOException($"解凍先の空き容量が足りません (必要: {Format.Bytes(needed)}、空き: {Format.Bytes(drive.AvailableFreeSpace)})。");
        }
        catch (IOException) { throw; }
        catch { /* 調べられないドライブは確認しない */ }
    }

    // ------------------------------------------------------------------ 修復

    private static void RepairFailed(ExtractReport report, IArchiveSource source, List<int> failed, Dictionary<int, string> plan,
                                     string staging, StagingSink sink, string? password, int? codePage, string openPath,
                                     IReadOnlyList<string>? parts, ExtractOptions opt, IProgress<ExtractProgress>? progress,
                                     CancellationToken cancel, List<string> temps)
    {
        report.RepairLog.Add($"{failed.Count} 個のファイルで問題が見つかったため、修復を試みます。");

        // (1) 予備エンジン (別実装) で取り出し直す
        if (source is SevenZipSource && parts == null)
        {
            progress?.Report(new("修復中: 予備エンジンで再試行", 0, 0));
            var targets = failed.Select(i => new FallbackEngine.Target(source.Entries[i].Path, Path.Combine(staging, plan[i]),
                                                                        source.Entries[i].Size, source.Entries[i].Crc)).ToList();
            var ok = FallbackEngine.TryExtract(source.Volumes, password, codePage, targets, cancel, m => report.RepairLog.Add(m));
            foreach (var i in failed.Where(i => ok.Contains(source.Entries[i].Path)).ToList())
            {
                sink.States[i] = new EntryState(true, null, "予備エンジン (SharpCompress) で正しく取り出せました");
                sink.ApplyMetadata(source.Entries[i], Path.Combine(staging, plan[i]));
                failed.Remove(i);
            }
            if (ok.Count > 0) report.RepairLog.Add($"予備エンジンで {ok.Count} 個を復旧しました。");
        }

        // (2) ZIP の構造 (目次) を作り直して取り出し直す
        if (failed.Count > 0 && source.IsZip && parts == null && source is SevenZipSource)
        {
            progress?.Report(new("修復中: ZIP の構造を再構築", 0, 0));
            string rebuilt = Path.Combine(Path.GetDirectoryName(staging)!, $".veriarc-repair-{Guid.NewGuid():N}"[..28] + ".zip");
            temps.Add(rebuilt);
            try
            {
                var rr = ZipRepair.Rebuild(openPath, rebuilt, cancel);
                report.RepairLog.Add($"ZIP の構造を作り直しました ({rr.Entries} 個のファイルを検出)。");
                report.RepairLog.AddRange(rr.Notes);
                using var arc = SevenZipArchive.Open(rebuilt, new OpenOptions { ZipCodePage = codePage, Password = password, Cancel = cancel });
                var byPath = arc.Entries.GroupBy(e => e.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last());
                var map = new Dictionary<int, string>();
                var back = new Dictionary<int, int>();
                foreach (var i in failed)
                {
                    if (byPath.TryGetValue(source.Entries[i].Path, out var re))
                    {
                        map[re.Index] = plan[i];
                        back[re.Index] = i;
                    }
                }
                if (map.Count > 0)
                {
                    var sink2 = new StagingSink(staging, map, opt, progress, cancel) { PasswordProvider = () => password };
                    arc.Extract(map.Keys.ToList(), sink2, false, cancel);
                    int n = 0;
                    foreach (var (ri, st) in sink2.States)
                    {
                        if (!st.Ok) continue;
                        int i = back[ri];
                        sink.States[i] = new EntryState(true, null, "ZIP の構造を作り直して正しく取り出せました");
                        failed.Remove(i);
                        n++;
                    }
                    if (n > 0) report.RepairLog.Add($"構造の再構築で {n} 個を復旧しました。");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                report.RepairLog.Add($"ZIP の構造の再構築に失敗しました: {e.Message}");
            }
        }

        if (failed.Count > 0)
            report.RepairLog.Add($"{failed.Count} 個は修復できませんでした (データそのものが失われているか壊れています)。" +
                                 (opt.KeepBrokenFiles ? "" : " 設定で「壊れたファイルも残す」をオンにすると、取り出せた部分だけ保存できます。"));
    }

    // ------------------------------------------------------------------ ファイル操作

    public static string UniquePath(string path, bool isDir)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!;
        string name = Path.GetFileName(path);
        string stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
        string ext = isDir ? "" : Path.GetExtension(name);
        for (int n = 2; ; n++)
        {
            string c = Path.Combine(dir, $"{stem} ({n}){ext}");
            if (!File.Exists(c) && !Directory.Exists(c)) return c;
        }
    }

    private static void MergeMove(string src, string dst, ConflictPolicy policy, ExtractReport report)
    {
        Directory.CreateDirectory(dst);
        foreach (var d in Directory.EnumerateDirectories(src))
            MergeMove(d, Path.Combine(dst, Path.GetFileName(d)), policy, report);
        foreach (var f in Directory.EnumerateFiles(src))
        {
            string t = Path.Combine(dst, Path.GetFileName(f));
            if (!File.Exists(t)) File.Move(f, t);
            else if (policy == ConflictPolicy.Overwrite) ReplaceFile(f, t);
            else if (policy == ConflictPolicy.Rename) File.Move(f, UniquePath(t, false));
            else report.Skipped.Add(new(t, "同じ名前のファイルが既にあるため解凍しませんでした"));
        }
        try { Directory.SetLastWriteTimeUtc(dst, Directory.GetLastWriteTimeUtc(src)); } catch { }
    }

    private static void ReplaceFile(string src, string dst)
    {
        var a = File.GetAttributes(dst);
        if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(dst, a & ~FileAttributes.ReadOnly);
        File.Move(src, dst, overwrite: true);
    }

    private static void ClearDirectory(string dir)
    {
        foreach (var e in Directory.EnumerateFileSystemEntries(dir).ToList()) ForceDelete(e);
    }

    public static void ForceDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            else if (Directory.Exists(path))
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(path, true);
            }
        }
        catch { }
    }

    private static ExtractOptions Clone(ExtractOptions o) => new()
    {
        Mode = o.Mode, SingleFileWithoutFolder = o.SingleFileWithoutFolder, Conflict = o.Conflict, SkipMacJunk = o.SkipMacJunk,
        KeepBrokenFiles = o.KeepBrokenFiles, ExtractInnerTar = o.ExtractInnerTar, Repair = o.Repair,
        RestoreTimestamps = o.RestoreTimestamps, RestoreAttributes = o.RestoreAttributes, DetectEncoding = o.DetectEncoding,
        ForceCodePage = o.ForceCodePage, Password = o.Password, PasswordProvider = o.PasswordProvider,
        OnlyPaths = o.OnlyPaths, StripPrefix = o.StripPrefix, BaseNameOverride = o.BaseNameOverride,
    };

    // ------------------------------------------------------------------ 書き込み先

    internal sealed record EntryState(bool Ok, string? Reason, string? RecoveredBy = null);

    internal sealed class StagingSink(string staging, Dictionary<int, string> plan, ExtractOptions opt,
                                      IProgress<ExtractProgress>? progress, CancellationToken cancel) : IExtractSink
    {
        public Dictionary<int, EntryState> States { get; } = new();
        public Func<string?>? PasswordProvider { get; set; }
        private string? _current;
        private long _lastReport;

        public void Reset() => States.Clear();

        /// <summary>暗号化された項目がすべてデータエラー/CRC エラーになった = パスワード違いの可能性が高い。</summary>
        public bool LooksLikeWrongPassword { get; private set; }
        private int _encOk, _encBad;

        public Stream? OpenEntry(ArchiveEntry e)
        {
            if (!plan.TryGetValue(e.Index, out var rel)) return null;
            string full = Path.Combine(staging, rel);
            _current = rel;
            try
            {
                if (e.IsDir)
                {
                    Directory.CreateDirectory(full);
                    return null;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                return new FileStream(full, new FileStreamOptions
                {
                    Mode = FileMode.Create,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = 1 << 20,
                    PreallocationSize = e.Size is > 0 and < (1UL << 42) ? (long)e.Size : 0,
                });
            }
            catch (Exception ex)
            {
                States[e.Index] = new EntryState(false, $"書き込めません: {ex.Message}");
                return null;
            }
        }

        public void EntryDone(ArchiveEntry e, OperationResult result, long written, uint crc, bool hadStream)
        {
            if (!plan.TryGetValue(e.Index, out var rel)) return;
            if (e.IsDir)
            {
                States[e.Index] = new EntryState(result == OperationResult.OK || result == OperationResult.DataAfterEnd, result == OperationResult.OK ? null : Describe(result, e.Encrypted));
                return;
            }
            if (!hadStream && States.ContainsKey(e.Index)) return;   // 書き込み先を開けなかった (理由は記録済み)
            string full = Path.Combine(staging, rel);
            bool ok = result is OperationResult.OK or OperationResult.DataAfterEnd;
            string? reason = ok ? null : Describe(result, e.Encrypted);
            if (ok && e.Size > 0 && written != (long)e.Size)
            {
                ok = false;
                reason = $"サイズが一致しません ({written:N0} / {e.Size:N0} バイト)";
            }
            if (ok && e.Crc is uint want && want != 0 && crc != want && written > 0)
            {
                ok = false;
                reason = "書き込んだデータの CRC が一致しません";
            }
            if (e.Encrypted)
            {
                if (ok) _encOk++;
                else if (result is OperationResult.DataError or OperationResult.CrcError or OperationResult.WrongPassword) _encBad++;
                LooksLikeWrongPassword = _encOk == 0 && _encBad > 0;
            }
            States[e.Index] = new EntryState(ok, reason);
            if (ok) ApplyMetadata(e, full);
        }

        public void ApplyMetadata(ArchiveEntry e, string full)
        {
            try
            {
                if (opt.RestoreTimestamps)
                {
                    if (e.MTime is DateTime mt) File.SetLastWriteTimeUtc(full, mt);
                    if (e.CTime is DateTime ct) File.SetCreationTimeUtc(full, ct);
                }
                // 読み取り専用・隠し・システムの 3 つだけ復元する (上位ビットは Unix の権限)
                uint a = e.Attrib & 0x7;
                if (opt.RestoreAttributes && a != 0) File.SetAttributes(full, (FileAttributes)a | File.GetAttributes(full));
            }
            catch { }
        }

        public void Progress(ulong completed, ulong total)
        {
            long now = Environment.TickCount64;
            if (now - _lastReport < 80 && completed < total) return;
            _lastReport = now;
            progress?.Report(new("解凍中", (long)completed, (long)total, _current));
        }

        public string? GetPassword() => PasswordProvider?.Invoke();

        public static string Describe(OperationResult r, bool encrypted) => r switch
        {
            OperationResult.UnsupportedMethod => "未対応の圧縮方式です",
            OperationResult.DataError => encrypted ? "データエラー (パスワードが違う可能性があります)" : "データが壊れています",
            OperationResult.CrcError => encrypted ? "CRC エラー (パスワードが違う可能性があります)" : "CRC エラー (データが壊れています)",
            OperationResult.Unavailable => "データを読めません (分割ファイルが足りない可能性があります)",
            OperationResult.UnexpectedEnd => "アーカイブが途中で切れています",
            OperationResult.IsNotArc or OperationResult.HeadersError => "ヘッダーが壊れています",
            OperationResult.WrongPassword => "パスワードが違います",
            _ => $"エラー ({(int)r})",
        };
    }
}
