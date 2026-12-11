using System.Text;

namespace VeriArc;

/// <summary>
/// アーカイブ内のパスを Windows で安全に作れる相対パスへ変換する。
///  - "..", ドライブ名, 先頭の "\" を取り除く (解凍先の外へ書き込ませない)
///  - Windows で使えない文字 (&lt;&gt;:"|?* と制御文字) を全角に置き換える
///  - 末尾のピリオド・空白、予約名 (CON, NUL, COM1 ...) を回避する
///  - 大文字小文字だけが違う名前 (Linux で作られたアーカイブ) は "名前 (2)" にする
/// 同じディレクトリ内のファイルは必ず同じ変換後ディレクトリに入るよう、ディレクトリ単位で対応表を持つ。
/// </summary>
public sealed class PathMapper
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    // 元のパス (大文字小文字を区別) → 変換後のパス
    private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
    // 変換後のパス (大文字小文字を区別しない) → 元のパス
    private readonly Dictionary<string, string> _taken = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>名前を変えた項目 (元 → 変換後)。報告用。</summary>
    public List<(string From, string To)> Renamed { get; } = new();

    /// <summary>変換後の相対パスを返す。空 (= 解凍先そのもの) になる場合は null。</summary>
    public string? Map(string archivePath)
    {
        var parts = Split(archivePath);
        if (parts.Count == 0) return null;
        string origPrefix = "", mapped = "";
        for (int i = 0; i < parts.Count; i++)
        {
            origPrefix = origPrefix.Length == 0 ? parts[i] : origPrefix + "\\" + parts[i];
            if (_map.TryGetValue(origPrefix, out var m))
            {
                mapped = m;
                continue;
            }
            string comp = SanitizeComponent(parts[i]);
            string candidate = mapped.Length == 0 ? comp : mapped + "\\" + comp;
            if (_taken.ContainsKey(candidate))
            {
                // 大文字小文字違い・無害化の結果が衝突 → 番号を付ける
                string stem = Path.GetFileNameWithoutExtension(comp), ext = Path.GetExtension(comp);
                for (int n = 2; ; n++)
                {
                    string c = (mapped.Length == 0 ? "" : mapped + "\\") + $"{stem} ({n}){ext}";
                    if (!_taken.ContainsKey(c)) { candidate = c; break; }
                }
            }
            _taken[candidate] = origPrefix;
            _map[origPrefix] = candidate;
            if (!string.Equals(Path.GetFileName(candidate), parts[i], StringComparison.Ordinal))
                Renamed.Add((origPrefix, candidate));
            mapped = candidate;
        }
        return mapped;
    }

    /// <summary>パスを要素に分ける。危険な要素 (., .., ドライブ名, UNC) は捨てる。</summary>
    public static List<string> Split(string path)
    {
        var result = new List<string>();
        foreach (var raw in path.Split('\\', '/'))
        {
            string p = raw;
            if (p.Length == 0 || p == "." || p == "..") continue;
            if (result.Count == 0 && p.Length == 2 && p[1] == ':' && char.IsAsciiLetter(p[0])) continue;   // C:
            if (p.Trim().Trim('.').Length == 0) continue;   // "...", "  " など、Windows では作れない名前
            result.Add(p);
        }
        return result;
    }

    public static string SanitizeComponent(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(c switch
            {
                '<' => '＜', '>' => '＞', ':' => '：', '"' => '＂', '|' => '｜', '?' => '？', '*' => '＊',
                < ' ' => '_',
                _ => c,
            });
        }
        // 末尾のピリオドと空白は Windows が勝手に削るため、別の文字にする
        int end = sb.Length;
        while (end > 0 && (sb[end - 1] == '.' || sb[end - 1] == ' ')) end--;
        for (int i = end; i < sb.Length; i++) sb[i] = sb[i] == '.' ? '．' : '_';
        // 先頭の空白も扱いにくいので置き換える
        for (int i = 0; i < sb.Length && sb[i] == ' '; i++) sb[i] = '_';

        string s = sb.ToString();
        string stem = s.Split('.')[0].TrimEnd(' ');
        if (Reserved.Contains(stem)) s = "_" + s;
        // NTFS の 1 要素の上限 (255 文字) に収める。拡張子は残す
        if (s.Length > 255)
        {
            string ext = Path.GetExtension(s);
            if (ext.Length > 32) ext = "";
            s = s[..(255 - ext.Length)] + ext;
        }
        return s;
    }

    /// <summary>Mac が作るゴミ (__MACOSX フォルダ、.DS_Store) か。</summary>
    public static bool IsMacJunk(string archivePath)
    {
        var parts = archivePath.Split('\\', '/');
        if (parts.Any(p => p.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))) return true;
        return parts[^1].Equals(".DS_Store", StringComparison.OrdinalIgnoreCase);
    }
}
