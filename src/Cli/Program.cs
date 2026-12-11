using System.Text;
using VeriArc;
using VeriArc.Compression;
using VeriArc.Extraction;
using VeriArc.Repair;
using VeriArc.SevenZip;

Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    Console.WriteLine("""
        varc - VeriArc コマンドライン版

          varc x <アーカイブ> [-o 解凍先] [--mode smart|here|folder] [-p パスワード] [--keep-broken] [--no-repair]
          varc t <アーカイブ> [-p パスワード]          テスト (CRC を確認)
          varc l <アーカイブ> [-p パスワード]          一覧
          varc a <アーカイブ> <ファイル/フォルダ>... [-f 7z|zip|tar] [-mx 0-9] [-p パスワード] [--no-verify]
          varc repair <壊れた.zip> [-o 修復後.zip]    ZIP の構造を作り直す
          varc formats                               対応形式の一覧

        解凍先を省略するとアーカイブと同じフォルダ。--mode smart (既定) は、中身がフォルダ 1 つならそのまま、
        ファイルが散らばっていれば「アーカイブ名」フォルダを作ります。
        """);
    return 0;
}

string cmd = args[0].ToLowerInvariant();
var rest = args.Skip(1).ToList();
string? Opt(string name)
{
    int i = rest.IndexOf(name);
    if (i < 0 || i + 1 >= rest.Count) return null;
    string v = rest[i + 1];
    rest.RemoveRange(i, 2);
    return v;
}
bool Flag(string name) => rest.Remove(name);

string? password = Opt("-p");
string? output = Opt("-o");
string? mode = Opt("--mode");
string? format = Opt("-f");
string? level = Opt("-mx");
bool keepBroken = Flag("--keep-broken");
bool noRepair = Flag("--no-repair");
bool noVerify = Flag("--no-verify");

Func<bool, string?> ask = retry =>
{
    if (password != null && !retry) return password;
    Console.Write(retry ? "パスワードが違います。もう一度入力: " : "パスワード: ");
    return Console.ReadLine();
};
var progress = new Progress<ExtractProgress>(p =>
{
    if (p.Total > 0) Console.Error.Write($"\r{p.Phase} {100.0 * p.Completed / p.Total,5:0.0}%   ");
});

try
{
    switch (cmd)
    {
        case "x":
        {
            string arc = rest[0];
            string dest = output ?? Path.GetDirectoryName(Path.GetFullPath(arc))!;
            var opt = new ExtractOptions
            {
                Mode = mode switch { "here" => ExtractMode.Here, "folder" => ExtractMode.Subfolder, _ => ExtractMode.Smart },
                KeepBrokenFiles = keepBroken,
                Repair = !noRepair,
                Password = password,
                PasswordProvider = ask,
            };
            var r = ArchiveExtractor.Extract(arc, dest, opt, progress);
            Console.Error.Write("\r                              \r");
            PrintReport(r);
            return r.Success ? 0 : 2;
        }
        case "t":
        {
            var r = ArchiveTester.Test(rest[0], ask, password, progress);
            Console.Error.Write("\r                              \r");
            PrintReport(r);
            return r.Success ? 0 : 2;
        }
        case "l":
        {
            var resolved = VolumeNames.Resolve(rest[0]);
            int? cp = resolved.ConcatParts == null && ZipRepair.LooksLikeZip(resolved.OpenPath) ? ZipRepair.DetectNameCodePage(resolved.OpenPath, out _) : null;
            using var a = SevenZipArchive.Open(resolved.OpenPath, new OpenOptions { Password = password, PasswordProvider = ask, ZipCodePage = cp }, resolved.ConcatParts);
            Console.WriteLine($"形式: {a.Format.Name}  項目: {a.Entries.Count}  ソリッド: {a.IsSolid}  エラー: {a.ErrorFlags}");
            foreach (var e in a.Entries)
                Console.WriteLine($"{(e.IsDir ? "D" : " ")}{(e.Encrypted ? "*" : " ")} {e.Size,14:N0} {e.MTime?.ToLocalTime():yyyy-MM-dd HH:mm} {e.Crc:X8} {e.Path}");
            return 0;
        }
        case "a":
        {
            string arc = rest[0];
            string ext = Path.GetExtension(arc).TrimStart('.').ToLowerInvariant();
            var opt = new CompressOptions
            {
                Format = format ?? (ext is "zip" or "tar" or "7z" ? ext : "7z"),
                Level = int.TryParse(level, out int lv) ? lv : 5,
                Password = password,
                Verify = !noVerify,
            };
            var r = ArchiveCreator.Create(arc, rest.Skip(1).ToList(), opt, new Progress<CompressProgress>(p =>
            {
                if (p.Total > 0) Console.Error.Write($"\r{p.Phase} {100.0 * p.Completed / p.Total,5:0.0}%   ");
            }));
            Console.Error.Write("\r                              \r");
            Console.WriteLine(r.Success ? $"作成しました: {r.OutputPath} ({r.Files} ファイル, {Format.Bytes(r.InputBytes)} → {Format.Bytes(r.OutputBytes)}, {Format.Duration(r.Elapsed)})"
                                        : $"失敗: {r.Error}");
            if (r.Verified) Console.WriteLine("  検証: すべてのファイルの CRC が元ファイルと一致しました。");
            foreach (var w in r.Warnings) Console.WriteLine("  警告: " + w);
            return r.Success ? 0 : 2;
        }
        case "repair":
        {
            string src = rest[0];
            string dst = output ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(src))!, Path.GetFileNameWithoutExtension(src) + ".repaired.zip");
            var rr = ZipRepair.Rebuild(src, dst);
            Console.WriteLine($"{rr.Entries} 個のファイルを検出して {dst} を作成しました。");
            foreach (var n in rr.Notes) Console.WriteLine("  " + n);
            return 0;
        }
        case "formats":
            SevenZipLibrary.EnsureLoaded();
            Console.WriteLine($"7z.dll {SevenZipLibrary.Version} ({SevenZipLibrary.LoadedPath})");
            foreach (var f in SevenZipLibrary.Formats)
                Console.WriteLine($"  {f.Name,-12} {(f.CanUpdate ? "作成可" : "      ")} {string.Join(' ', f.Extensions)}");
            return 0;
        default:
            Console.Error.WriteLine($"不明なコマンド: {cmd}");
            return 1;
    }
}
catch (Exception e)
{
    Console.Error.WriteLine($"エラー: {e.Message}");
    return 1;
}

static void PrintReport(ExtractReport r)
{
    if (r.FatalError != null) Console.WriteLine($"失敗: {r.FatalError}");
    else if (r.Canceled) Console.WriteLine("中止しました。");
    else Console.WriteLine($"{(r.Success ? "成功" : "一部失敗")}: {r.Files} ファイル / {r.Directories} フォルダ, {Format.Bytes(r.Bytes)}, {Format.Duration(r.Elapsed)} [{r.FormatName}]");
    foreach (var o in r.Outputs) Console.WriteLine($"  → {o}");
    foreach (var n in r.Notes) Console.WriteLine($"  {n}");
    foreach (var n in r.RepairLog) Console.WriteLine($"  [修復] {n}");
    foreach (var e in r.Recovered) Console.WriteLine($"  復旧: {e.Path} — {e.Reason}");
    foreach (var e in r.Failed.Take(50)) Console.WriteLine($"  失敗: {e.Path} — {e.Reason}");
    foreach (var e in r.Skipped.Take(20)) Console.WriteLine($"  スキップ: {e.Path} — {e.Reason}");
}
