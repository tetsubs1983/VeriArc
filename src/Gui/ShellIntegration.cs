using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;

namespace VeriArc.Gui;

/// <summary>
/// エクスプローラー連携 (HKEY_CURRENT_USER のみ。管理者権限不要)。
///  - 右クリックメニュー: アーカイブには「VeriArc で解凍」、すべてのファイル/フォルダには「VeriArc で圧縮」
///  - 関連付け: ダブルクリックで VeriArc を起動 (既定ではその場で解凍)
/// Windows 11 では右クリックメニューは「その他のオプションを確認」(Shift + 右クリック) の中に表示される。
/// </summary>
public static class ShellIntegration
{
    public const string ProgId = "VeriArc.Archive";
    private const string ExtractKey = "VeriArc.Extract";
    private const string CompressKey = "VeriArc.Compress";

    /// <summary>右クリックメニューを付ける拡張子。</summary>
    public static readonly string[] MenuExtensions =
    [
        "zip", "zipx", "rar", "7z", "tar", "gz", "tgz", "bz2", "tbz2", "tbz", "xz", "txz", "zst", "tzst", "lzma", "z",
        "lzh", "lha", "cab", "arj", "iso", "wim", "cpio", "rpm", "deb", "xar", "001",
    ];

    /// <summary>関連付けの候補 (設定画面に並べる) と既定でオンにするか。</summary>
    public static readonly (string Ext, bool Default)[] AssociationCandidates =
    [
        ("zip", true), ("rar", true), ("7z", true), ("tar", true), ("gz", true), ("tgz", true), ("bz2", true),
        ("xz", true), ("zst", true), ("lzh", true), ("cab", true), ("001", true), ("zipx", true), ("tbz2", false),
        ("txz", false), ("lha", true), ("arj", false), ("iso", false), ("wim", false),
    ];

    /// <summary>テスト用に登録先のルートを差し替えられるようにしている。</summary>
    public static string ClassesRoot { get; set; } = @"Software\Classes";

    /// <summary>登録する exe の場所。インストーラーはインストール先の exe を指定する。</summary>
    public static string ExePath { get; set; } = Environment.ProcessPath!;

    private static string Cmd(string args) => $"\"{ExePath}\" {args}";

    // ------------------------------------------------------------------ 右クリックメニュー

    private static readonly (string Verb, string Label, string Args)[] ExtractVerbs =
    [
        ("01smart", "ここに解凍 (フォルダは自動判定)", "--extract-smart \"%1\""),
        ("02folder", "アーカイブ名のフォルダに解凍", "--extract-folder \"%1\""),
        ("03here", "ここに解凍 (フォルダを作らない)", "--extract-here \"%1\""),
        ("04to", "解凍先を指定...", "--extract-to \"%1\""),
        ("05test", "テスト (壊れていないか確認)", "--test \"%1\""),
        ("06open", "VeriArc で開く", "--open \"%1\""),
    ];

    /// <summary>右クリックの「VeriArc で圧縮」に表示する形式名。</summary>
    public static string FormatLabel(string format) => format.ToLowerInvariant() switch { "7z" => "7z", "tar" => "tar", _ => "ZIP" };

    public static bool IsMenuRegistered() =>
        (RegisteredExe() ?? "").Equals(ExePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>登録されているが、別の場所の exe を指している (exe を移動した) か。</summary>
    public static string? MenuRegisteredElsewhere()
    {
        string? exe = RegisteredExe();
        return exe != null && !exe.Equals(ExePath, StringComparison.OrdinalIgnoreCase) ? exe : null;
    }

    private static string? RegisteredExe()
    {
        // 「VeriArc で圧縮」は 1 項目 (VeriArc.Compress\command)。以前の版のサブメニュー形式も判定する
        using var c = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\*\shell\{CompressKey}\command")
                      ?? Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\*\shell\{CompressKey}\shell\01dialog\command")
                      ?? Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\*\shell\{CompressKey}.01dialog\command");
        if (c?.GetValue(null) is not string s) return null;
        int a = s.IndexOf('"'), b = a >= 0 ? s.IndexOf('"', a + 1) : -1;
        return b > a ? s[(a + 1)..b] : null;
    }

    /// <param name="cascade">「VeriArc で解凍」をサブメニューにまとめるか。</param>
    /// <param name="quickFormat">「VeriArc で圧縮」で作る形式 (設定の既定の形式)。メニューの表示名に入れる。</param>
    public static void RegisterMenu(bool cascade, string quickFormat)
    {
        UnregisterMenu();
        string icon = $"\"{ExePath}\",0";
        foreach (var ext in MenuExtensions)
            WriteMenu($@"{ClassesRoot}\SystemFileAssociations\.{ext}\shell\{ExtractKey}", "VeriArc で解凍", icon, ExtractVerbs, cascade);
        // 圧縮はサブメニューを出さず、選ぶだけですぐに圧縮する (形式は VeriArc の設定で変更)
        foreach (var parent in new[] { @"*\shell", @"Directory\shell" })
        {
            using var k = Registry.CurrentUser.CreateSubKey($@"{ClassesRoot}\{parent}\{CompressKey}");
            k.SetValue("MUIVerb", $"VeriArc で圧縮 ({FormatLabel(quickFormat)})");
            k.SetValue("Icon", icon);
            // Player: 選択数の上限 (既定15個) をなくす。複数起動は ArgCollector で 1 つのアーカイブにまとめる
            k.SetValue("MultiSelectModel", "Player");
            using var c = k.CreateSubKey("command");
            c.SetValue(null, Cmd("--compress-quick \"%1\""));
        }
        NotifyAssocChanged();
    }

    private static void WriteMenu(string keyPath, string title, string icon, (string Verb, string Label, string Args)[] verbs, bool cascade)
    {
        if (cascade)
        {
            using var k = Registry.CurrentUser.CreateSubKey(keyPath);
            k.SetValue("MUIVerb", title);
            k.SetValue("Icon", icon);
            k.SetValue("SubCommands", "");
            foreach (var (verb, label, args) in verbs)
            {
                using var v = k.CreateSubKey($@"shell\{verb}");
                v.SetValue("MUIVerb", label);
                // Player: 選択数の上限 (既定15個) をなくす。複数起動は ArgCollector で 1 つにまとめる
                v.SetValue("MultiSelectModel", "Player");
                using var c = v.CreateSubKey("command");
                c.SetValue(null, Cmd(args));
            }
        }
        else
        {
            // サブメニューにしない場合は、項目ごとに別のキーで並べる
            string parent = keyPath[..keyPath.LastIndexOf('\\')];
            string baseName = keyPath[(keyPath.LastIndexOf('\\') + 1)..];
            foreach (var (verb, label, args) in verbs)
            {
                using var v = Registry.CurrentUser.CreateSubKey($@"{parent}\{baseName}.{verb}");
                v.SetValue("MUIVerb", "VeriArc: " + label);
                v.SetValue("Icon", icon);
                v.SetValue("MultiSelectModel", "Player");
                using var c = v.CreateSubKey("command");
                c.SetValue(null, Cmd(args));
            }

        }
    }

    /// <summary>
    /// 以前の版の形式 (「VeriArc で圧縮」がサブメニュー) や古い形式名で登録されていたら、登録し直す。
    /// 起動時に呼ぶので、更新しただけで右クリックメニューも新しくなる。
    /// </summary>
    public static void UpgradeMenuIfNeeded(bool cascade, string quickFormat)
    {
        try
        {
            if (!IsMenuRegistered()) return;
            using var k = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\*\shell\{CompressKey}");
            bool old = k == null || k.GetValue("SubCommands") != null || k.OpenSubKey("command") == null;
            bool labelStale = k?.GetValue("MUIVerb") as string != $"VeriArc で圧縮 ({FormatLabel(quickFormat)})";
            if (old || labelStale) RegisterMenu(cascade, quickFormat);
        }
        catch { }
    }

    public static void UnregisterMenu()
    {
        var root = Registry.CurrentUser;
        foreach (var ext in MenuExtensions)
            DeleteVerbs($@"{ClassesRoot}\SystemFileAssociations\.{ext}\shell", ExtractKey);
        foreach (var parent in new[] { @"*\shell", @"Directory\shell" })
            DeleteVerbs($@"{ClassesRoot}\{parent}", CompressKey);
        NotifyAssocChanged();

        void DeleteVerbs(string shellPath, string prefix)
        {
            using var k = root.OpenSubKey(shellPath, writable: true);
            if (k == null) return;
            foreach (var name in k.GetSubKeyNames())
                if (name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal))
                    k.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
        }
    }

    // ------------------------------------------------------------------ 関連付け (ダブルクリック)

    /// <summary>VeriArc が関連付け候補として登録されている拡張子。</summary>
    public static HashSet<string> AssociatedExtensions()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (ext, _) in AssociationCandidates)
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\.{ext}\OpenWithProgids");
            if (k?.GetValueNames().Contains(ProgId) == true) set.Add(ext);
        }
        return set;
    }

    /// <summary>
    /// 拡張子を VeriArc に関連付ける。Windows 10/11 は既定のアプリをユーザーが選んだ記録 (UserChoice) を
    /// アプリから書き換えられないため、他のアプリが既定になっている拡張子は「既定のアプリ」画面で選んでもらう。
    /// </summary>
    public static void RegisterAssociations(IEnumerable<string> extensions)
    {
        var exts = extensions.Select(e => e.TrimStart('.').ToLowerInvariant()).Distinct().ToList();
        UnregisterAssociations(keepProgId: true);
        string icon = FileIconPath() is string fi ? $"\"{fi}\"" : $"\"{ExePath}\",0";

        using (var p = Registry.CurrentUser.CreateSubKey($@"{ClassesRoot}\{ProgId}"))
        {
            p.SetValue(null, "VeriArc アーカイブ");
            p.SetValue("FriendlyTypeName", "VeriArc アーカイブ");
            using (var di = p.CreateSubKey("DefaultIcon")) di.SetValue(null, icon);
            using (var o = p.CreateSubKey(@"shell\open")) o.SetValue("MUIVerb", "VeriArc で解凍");
            using (var c = p.CreateSubKey(@"shell\open\command")) c.SetValue(null, Cmd("--dbl \"%1\""));
            using (var v = p.CreateSubKey(@"shell\view")) v.SetValue("MUIVerb", "VeriArc で中身を表示");
            using (var c = p.CreateSubKey(@"shell\view\command")) c.SetValue(null, Cmd("--open \"%1\""));
        }
        using (var app = Registry.CurrentUser.CreateSubKey($@"{ClassesRoot}\Applications\VeriArc.exe"))
        {
            app.SetValue("FriendlyAppName", "VeriArc");
            using (var c = app.CreateSubKey(@"shell\open\command")) c.SetValue(null, Cmd("--dbl \"%1\""));
            using var st = app.CreateSubKey("SupportedTypes");
            foreach (var e in exts) st.SetValue("." + e, "");
        }
        using (var cap = Registry.CurrentUser.CreateSubKey(@"Software\VeriArc\Capabilities"))
        {
            cap.SetValue("ApplicationName", "VeriArc");
            cap.SetValue("ApplicationDescription", "エラーに強いアーカイバ (RAR/ZIP/7z ほか)");
            using var fa = cap.CreateSubKey("FileAssociations");
            foreach (var e in exts) fa.SetValue("." + e, ProgId);
        }
        using (var ra = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            ra.SetValue("VeriArc", @"Software\VeriArc\Capabilities");

        foreach (var e in exts)
        {
            using var k = Registry.CurrentUser.CreateSubKey($@"{ClassesRoot}\.{e}");
            using (var ow = k.CreateSubKey("OpenWithProgids")) ow.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
            // ユーザーが既定のアプリを選んでいない拡張子は、そのまま VeriArc が開くようにする (元の値は退避)
            string? cur = k.GetValue(null) as string;
            if (cur != ProgId)
            {
                using var bk = Registry.CurrentUser.CreateSubKey(@"Software\VeriArc\Backup");
                bk.SetValue("." + e, cur ?? "");
                k.SetValue(null, ProgId);
            }
        }
        NotifyAssocChanged();
    }

    public static void UnregisterAssociations(bool keepProgId = false)
    {
        using (var bk = Registry.CurrentUser.OpenSubKey(@"Software\VeriArc\Backup", writable: true))
        {
            foreach (var (ext, _) in AssociationCandidates)
            {
                using var k = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\.{ext}", writable: true);
                if (k == null) continue;
                using (var ow = k.OpenSubKey("OpenWithProgids", writable: true)) ow?.DeleteValue(ProgId, throwOnMissingValue: false);
                if (k.GetValue(null) as string == ProgId)
                {
                    string? prev = bk?.GetValue("." + ext) as string;
                    if (string.IsNullOrEmpty(prev)) k.DeleteValue("", throwOnMissingValue: false);
                    else k.SetValue(null, prev);
                }
                bk?.DeleteValue("." + ext, throwOnMissingValue: false);
            }
        }
        if (!keepProgId)
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"{ClassesRoot}\{ProgId}", throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree($@"{ClassesRoot}\Applications\VeriArc.exe", throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\VeriArc\Capabilities", throwOnMissingSubKey: false);
            using var ra = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true);
            ra?.DeleteValue("VeriArc", throwOnMissingValue: false);
        }
        NotifyAssocChanged();
    }

    // ------------------------------------------------------------------ 既定のアプリ

    private const string FileExtsKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts";

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryStringW(uint flags, int str, string assoc, string? extra, System.Text.StringBuilder? output, ref uint size);

    private static string? Assoc(string ext, int what)
    {
        var sb = new System.Text.StringBuilder(1024);
        uint n = 1024;
        return AssocQueryStringW(0, what, "." + ext.TrimStart('.'), null, sb, ref n) == 0 ? sb.ToString() : null;
    }

    /// <summary>ダブルクリックで実際に開くアプリが VeriArc か (Windows が最終的に選ぶ ProgID で判定)。</summary>
    public static bool IsEffectiveDefault(string ext) =>
        string.Equals(Assoc(ext, 20 /* ASSOCSTR_PROGID */), ProgId, StringComparison.OrdinalIgnoreCase);

    /// <summary>今その種類を開くアプリの名前 (表示用)。</summary>
    public static string? EffectiveAppName(string ext) =>
        Assoc(ext, 4 /* ASSOCSTR_FRIENDLYAPPNAME */) ?? Assoc(ext, 20);

    /// <summary>
    /// 関連付けを確定する。Windows 10/11 は「既定のアプリ」の選択を改ざん防止のハッシュ付きで記録しており
    /// (UserChoice / UserChoiceLatest)、アプリがその記録を書き込むことはできない。そこで、利用者の確認を得たうえで
    /// 他のアプリを指している選択の記録を取り除き、VeriArc の登録 (HKCU\Software\Classes\.ext) が使われるようにする。
    /// 戻り値は確定できなかった拡張子 (保護されている等)。
    /// </summary>
    public static List<string> MakeDefault(IEnumerable<string> extensions)
    {
        var failed = new List<string>();
        foreach (var raw in extensions)
        {
            string ext = raw.TrimStart('.').ToLowerInvariant();
            if (IsEffectiveDefault(ext)) continue;
            using (var k = Registry.CurrentUser.CreateSubKey($@"{ClassesRoot}\.{ext}")) k.SetValue(null, ProgId);
            try
            {
                using var fe = Registry.CurrentUser.OpenSubKey($@"{FileExtsKey}\.{ext}", writable: true);
                if (fe != null)
                {
                    foreach (var name in new[] { "UserChoiceLatest", "UserChoice" })
                        if (fe.GetSubKeyNames().Contains(name, StringComparer.OrdinalIgnoreCase)) fe.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
                }
            }
            catch { /* Windows に保護されている種類 */ }
            NotifyAssocChanged();
            if (!IsEffectiveDefault(ext)) failed.Add(ext);
        }
        NotifyAssocChanged();
        return failed;
    }

    /// <summary>関連付けたのに、別のアプリが開くようになっている拡張子。</summary>
    public static List<(string Ext, string App)> NotDefault(IEnumerable<string> extensions) =>
        extensions.Where(e => !IsEffectiveDefault(e)).Select(e => (e, EffectiveAppName(e) ?? "別のアプリ")).ToList();

    /// <summary>関連付けたファイルに付けるアイコン (アーカイブの書類のアイコン)。</summary>
    private static string? FileIconPath()
    {
        try
        {
            // インストール版は exe と同じ場所にある。無ければ埋め込みから設定フォルダへ書き出す
            string beside = Path.Combine(Path.GetDirectoryName(ExePath)!, "VeriArcFile.ico");
            if (File.Exists(beside)) return beside;
            using var s = typeof(ShellIntegration).Assembly.GetManifestResourceStream("VeriArc.Gui.FileIcon");
            if (s == null) return null;
            string dst = Path.Combine(AppSettings.Dir, "VeriArcFile.ico");
            Directory.CreateDirectory(AppSettings.Dir);
            using (var fs = File.Create(dst)) s.CopyTo(fs);
            return dst;
        }
        catch { return null; }
    }
    public static void OpenDefaultAppsSettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=VeriArc") { UseShellExecute = true });
        }
        catch
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    private static void NotifyAssocChanged() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
}
