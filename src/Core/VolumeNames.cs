using System.Text.RegularExpressions;

namespace VeriArc;

/// <summary>
/// 分割アーカイブの名前の判定。
///   name.part1.rar / name.part01.rar ...   (RAR 新方式) → 先頭は part1
///   name.rar, name.r00, name.r01 ...        (RAR 旧方式) → 先頭は .rar
///   name.zip, name.z01, name.z02 ...        (ZIP 分割)   → 7-Zip は .zip から開く (末尾に目次がある)
///   name.7z.001, name.zip.001, name.001     (連番分割)   → .001 から連結
/// </summary>
public static partial class VolumeNames
{
    [GeneratedRegex(@"^(?<base>.+)\.part(?<num>\d+)\.rar$", RegexOptions.IgnoreCase)]
    private static partial Regex RarPartRx();

    [GeneratedRegex(@"^(?<base>.+)\.r(?<num>\d{2,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex RarOldRx();

    [GeneratedRegex(@"^(?<base>.+)\.z(?<num>\d{2,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex ZipSplitRx();

    [GeneratedRegex(@"^(?<base>.+)\.(?<num>\d{3,})$")]
    private static partial Regex NumberedRx();

    /// <summary>"name.7z.001" → base = "name.7z", number = 1。</summary>
    public static bool TryParseNumbered(string fileName, out string baseName, out int number)
    {
        var m = NumberedRx().Match(fileName);
        if (m.Success && int.TryParse(m.Groups["num"].Value, out number))
        {
            baseName = m.Groups["base"].Value;
            return true;
        }
        baseName = fileName;
        number = 0;
        return false;
    }

    public sealed record Resolved(string OpenPath, IReadOnlyList<string>? ConcatParts, string? Note);

    /// <summary>
    /// どの分割ファイルを指定されても、開くべきファイル (と連結すべきパート) を返す。
    /// </summary>
    public static Resolved Resolve(string path)
    {
        path = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(path)!;
        string name = Path.GetFileName(path);

        var m = RarPartRx().Match(name);
        if (m.Success)
        {
            string num = m.Groups["num"].Value;
            string first = $"{m.Groups["base"].Value}.part{1.ToString().PadLeft(num.Length, '0')}.rar";
            string fp = Path.Combine(dir, first);
            if (!string.Equals(first, name, StringComparison.OrdinalIgnoreCase))
                return File.Exists(fp) ? new(fp, null, $"分割ファイルの先頭 ({first}) から開きます。")
                                       : new(path, null, $"分割ファイルの先頭 ({first}) が見つかりません。");
            return new(path, null, null);
        }

        m = RarOldRx().Match(name);
        if (m.Success)
        {
            string fp = Path.Combine(dir, m.Groups["base"].Value + ".rar");
            return File.Exists(fp) ? new(fp, null, $"分割ファイルの先頭 ({Path.GetFileName(fp)}) から開きます。")
                                   : new(path, null, $"分割ファイルの先頭 ({Path.GetFileName(fp)}) が見つかりません。");
        }

        m = ZipSplitRx().Match(name);
        if (m.Success)
        {
            string fp = Path.Combine(dir, m.Groups["base"].Value + ".zip");
            return File.Exists(fp) ? new(fp, null, $"分割 ZIP は最後のファイル ({Path.GetFileName(fp)}) から開きます。")
                                   : new(path, null, $"分割 ZIP の最後のファイル ({Path.GetFileName(fp)}) が見つかりません。");
        }

        if (TryParseNumbered(name, out var baseName, out int number))
        {
            int width = name.Length - baseName.Length - 1;
            var parts = new List<string>();
            for (int i = 1; ; i++)
            {
                string p = Path.Combine(dir, $"{baseName}.{i.ToString().PadLeft(width, '0')}");
                if (!File.Exists(p)) break;
                parts.Add(p);
            }
            if (parts.Count == 0) return new(path, null, $"分割ファイルの先頭 ({baseName}.{1.ToString().PadLeft(width, '0')}) が見つかりません。");
            // .001 しか無く、それ自体が単独のアーカイブ (7z の分割ではない) の場合も連結して問題ない
            return new(parts[0], parts, parts.Count > 1 ? $"{parts.Count} 個の分割ファイルを連結して開きます。" : null);
        }
        return new(path, null, null);
    }

    /// <summary>
    /// 解凍先のフォルダ名に使う「アーカイブの名前」。
    /// photos.part1.rar → photos, data.tar.gz → data, backup.7z.001 → backup
    /// </summary>
    public static string BaseName(string path)
    {
        string name = Path.GetFileName(path);
        var m = RarPartRx().Match(name);
        if (m.Success) return m.Groups["base"].Value;
        if (TryParseNumbered(name, out var b, out _)) name = b;
        string stem = Path.GetFileNameWithoutExtension(name);
        // 二重拡張子 (.tar.gz など)
        if (Path.GetExtension(stem).Equals(".tar", StringComparison.OrdinalIgnoreCase)) stem = Path.GetFileNameWithoutExtension(stem);
        stem = stem.TrimEnd('.', ' ');
        return stem.Length > 0 ? stem : name;
    }

    /// <summary>このファイルが「先頭ではない分割ファイル」か (右クリックでまとめて選ばれた時に重複して解凍しないため)。</summary>
    public static bool IsNonFirstVolume(string path)
    {
        string name = Path.GetFileName(path);
        var m = RarPartRx().Match(name);
        if (m.Success) return int.TryParse(m.Groups["num"].Value, out int n) && n > 1;
        if (RarOldRx().IsMatch(name)) return true;
        if (ZipSplitRx().IsMatch(name)) return true;
        if (TryParseNumbered(name, out _, out int num)) return num > 1;
        return false;
    }
}
