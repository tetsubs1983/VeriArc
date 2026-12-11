using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VeriArc.Compression;
using VeriArc.Extraction;

namespace VeriArc.Gui;

/// <summary>
/// 起動引数:
///   (なし)                         ようこそ画面
///   &lt;アーカイブ&gt;                    中身を表示 (exe にドロップした場合など)
///   --dbl &lt;アーカイブ&gt;              ダブルクリック (設定に従い その場で解凍 / 中身を表示。Shift で逆)
///   --open &lt;アーカイブ&gt;             中身を表示
///   --extract-smart &lt;...&gt;          ここに解凍 (フォルダは自動判定)
///   --extract-folder &lt;...&gt;         アーカイブ名のフォルダに解凍
///   --extract-here &lt;...&gt;           ここに解凍 (フォルダを作らない)
///   --extract-to &lt;...&gt;             解凍先を指定
///   --test &lt;...&gt;                   テスト
///   --compress &lt;...&gt;               圧縮ダイアログ
///   --compress-quick &lt;...&gt;         すぐに圧縮 (右クリック「VeriArc で圧縮」。形式は設定の既定)
///   --compress-zip / --compress-7z &lt;...&gt;   形式を指定してすぐに圧縮
///   --register-menu / --unregister-menu / --register-assoc / --unregister-assoc   登録/解除して終了 (インストーラー用)
///   --snapshot &lt;png&gt; [--window main|settings|compress|extract|progress] [--tab n]   画面を画像に保存して終了 (確認用)
/// 右クリックメニューで複数選択されると項目ごとに起動されるので、ArgCollector で 1 つのプロセスにまとめる。
/// </summary>
public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();
    public static string TempRoot => Path.Combine(Path.GetTempPath(), "VeriArc");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Settings = AppSettings.Load();
        var (cmd, paths, opts) = ParseArgs(e.Args);
        CleanupTemp();
        if (cmd is "" or "open" or "dbl" or "compress-quick") ShellIntegration.UpgradeMenuIfNeeded(Settings.ContextMenuCascade, Settings.DefaultFormat);

        try
        {
            switch (cmd)
            {
                case "register-menu": ShellIntegration.RegisterMenu(Settings.ContextMenuCascade, Settings.DefaultFormat); Shutdown(0); return;
                case "unregister-menu": ShellIntegration.UnregisterMenu(); Shutdown(0); return;
                case "register-assoc":
                    ShellIntegration.RegisterAssociations(Settings.AssociatedExtensions.Count > 0 ? Settings.AssociatedExtensions
                        : ShellIntegration.AssociationCandidates.Where(c => c.Default).Select(c => c.Ext).ToList());
                    Shutdown(0); return;
                case "unregister-assoc": ShellIntegration.UnregisterAssociations(); Shutdown(0); return;
                case "snapshot": RunSnapshot(paths, opts); return;
                case "uninstall": RunUninstall(opts.ContainsKey("quiet")); return;
                case "elevated-copy":
                    // インストーラーから管理者として起動され、Program Files へファイルを置く
                    try { Installer.CopyFiles(paths[0]); Shutdown(0); }
                    catch { Shutdown(2); }
                    return;
            }
        }
        catch
        {
            Shutdown(1);
            return;
        }

        // VeriArc-Setup.exe として起動 → インストール画面
        if (cmd == "install" || (cmd.Length == 0 && paths.Count == 0 && Installer.IsSetupExe()))
        {
            var sw = new SetupWindow(Settings);
            MainWindow = sw;
            ShutdownMode = ShutdownMode.OnLastWindowClose;
            sw.Show();
            return;
        }

        switch (cmd)
        {
            case "dbl":
            {
                if (paths.Count == 0) { ShowMain(null); return; }
                bool extract = (Settings.DoubleClick == DoubleClickAction.ExtractHere) ^ ShellUtil.IsShiftDown;
                if (extract) QuickExtract(paths, Settings.DefaultMode);
                else ShowMain(paths[0]);
                return;
            }
            case "open":
                ShowMain(paths.FirstOrDefault());
                return;
            case "extract-smart":
            case "extract-folder":
            case "extract-here":
            {
                var all = ArgCollector.Collect(cmd, paths);
                if (all == null) { Shutdown(); return; }
                QuickExtract(all, cmd switch { "extract-folder" => ExtractMode.Subfolder, "extract-here" => ExtractMode.Here, _ => ExtractMode.Smart });
                return;
            }
            case "extract-to":
            {
                var all = ArgCollector.Collect(cmd, paths);
                if (all == null || all.Count == 0) { Shutdown(); return; }
                all = FirstVolumesOnly(all);
                var dlg = new ExtractDialog(Settings, all[0], all.Count > 1 ? $"{all.Count} 個のアーカイブ" : null) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
                if (dlg.ShowDialog() != true) { Shutdown(); return; }
                var jobs = all.Select(a =>
                {
                    var o = Settings.ToExtractOptions(dlg.Mode);
                    o.Conflict = dlg.Conflict;
                    o.Password = dlg.Password;
                    return (Job)new ExtractJob { Archive = a, DestDir = dlg.DestDir, Options = o };
                }).ToList();
                RunJobs(jobs, null);
                return;
            }
            case "test":
            {
                var all = ArgCollector.Collect(cmd, paths);
                if (all == null) { Shutdown(); return; }
                RunJobs(FirstVolumesOnly(all).Select(a => (Job)new TestJob { Archive = a }).ToList(), null);
                return;
            }
            case "compress":
            {
                var all = ArgCollector.Collect(cmd, paths);
                if (all == null) { Shutdown(); return; }
                ShowCompress(all, null);
                return;
            }
            case "compress-quick":
            case "compress-zip":
            case "compress-7z":
            {
                // 右クリックの「VeriArc で圧縮」: 設定の形式・レベルで、ダイアログを出さずにすぐ圧縮する
                var all = ArgCollector.Collect(cmd, paths);
                if (all == null || all.Count == 0) { Shutdown(); return; }
                string fmt = cmd switch
                {
                    "compress-zip" => "zip",
                    "compress-7z" => "7z",
                    _ => ArchiveCreator.SupportedFormats.Contains(Settings.DefaultFormat) ? Settings.DefaultFormat : "zip",
                };
                var opt = Settings.ToCompressOptions(fmt);
                RunJobs([new CompressJob { Output = ArchiveCreator.SuggestName(all, fmt), Sources = all, Options = opt }], null);
                return;
            }
            default:
                // exe にファイルをドロップした場合など
                if (paths.Count == 1 && File.Exists(paths[0]) && LooksLikeArchive(paths[0])) ShowMain(paths[0]);
                else if (paths.Count > 0) ShowCompress(paths, null);
                else ShowMain(null);
                return;
        }
    }

    private static (string cmd, List<string> paths, Dictionary<string, string> opts) ParseArgs(string[] raw)
    {
        string cmd = "";
        var paths = new List<string>();
        var opts = new Dictionary<string, string>();
        for (int i = 0; i < raw.Length; i++)
        {
            string a = raw[i];
            if (a.StartsWith("--"))
            {
                string name = a[2..];
                if (name is "window" or "tab" or "registry-root")
                {
                    opts[name] = i + 1 < raw.Length ? raw[++i] : "";
                    continue;
                }
                if (name is "quiet") { opts[name] = ""; continue; }
                if (cmd.Length == 0) cmd = name;
                continue;
            }
            // エクスプローラーからドライブ直下 "C:\" が渡されると末尾の \" がエスケープと解釈されるので補正
            string p = a.Trim().Trim('"');
            if (p.Length == 2 && p[1] == ':') p += "\\";
            if (p.Length > 0) paths.Add(p);
        }
        if (opts.TryGetValue("registry-root", out var root)) ShellIntegration.ClassesRoot = root;
        return (cmd, paths, opts);
    }

    // ------------------------------------------------------------------ 画面

    private void ShowMain(string? archive)
    {
        var w = new MainWindow(Settings);
        MainWindow = w;
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        w.Show();
        if (archive != null) w.LoadArchive(archive);
    }

    public static void ShowCompress(IReadOnlyList<string> sources, Window? owner)
    {
        var w = new CompressWindow(Settings, sources);
        if (owner != null) { w.Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        if (w.ShowDialog() == true && w.Job != null) RunJobs([w.Job], owner);
        else if (owner == null) Current.Shutdown();
    }

    /// <summary>進捗ウィンドウで処理を実行する。</summary>
    public static void RunJobs(IReadOnlyList<Job> jobs, Window? owner, int showDelayMs = 0)
    {
        if (jobs.Count == 0)
        {
            if (owner == null) Current.Shutdown();
            return;
        }
        var w = new ProgressWindow(Settings, jobs, showDelayMs);
        if (owner != null)
        {
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            w.Owner = owner;
        }
        Current.ShutdownMode = ShutdownMode.OnLastWindowClose;
        w.Start();
    }

    /// <summary>その場で解凍 (ダブルクリック・右クリック)。すぐ終わるときはウィンドウを出さない。</summary>
    private static void QuickExtract(IReadOnlyList<string> archives, ExtractMode mode)
    {
        var list = FirstVolumesOnly(archives);
        var jobs = list.Select(a => (Job)new ExtractJob
        {
            Archive = a,
            DestDir = Path.GetDirectoryName(Path.GetFullPath(a))!,
            Options = Settings.ToExtractOptions(mode),
        }).ToList();
        RunJobs(jobs, null, showDelayMs: 400);
    }

    /// <summary>分割アーカイブの 2 つ目以降が一緒に選ばれていたら除く (同じものを何度も解凍しないため)。</summary>
    private static List<string> FirstVolumesOnly(IReadOnlyList<string> paths)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths)
        {
            string open = VolumeNames.IsNonFirstVolume(p) ? VolumeNames.Resolve(p).OpenPath : Path.GetFullPath(p);
            if (seen.Add(open)) result.Add(VolumeNames.IsNonFirstVolume(p) && File.Exists(open) ? open : p);
        }
        return result;
    }

    public static bool LooksLikeArchive(string path)
    {
        string name = Path.GetFileName(path).ToLowerInvariant();
        if (VolumeNames.TryParseNumbered(name, out _, out _) || name.EndsWith(".rar") || System.Text.RegularExpressions.Regex.IsMatch(name, @"\.(r|z)\d{2,3}$"))
            return true;
        string ext = Path.GetExtension(name).TrimStart('.');
        return ShellIntegration.MenuExtensions.Contains(ext) || ext is "jar" or "apk" or "epub" or "msi";
    }

    /// <summary>ビューアーで開いたファイルの一時フォルダのうち、1 日以上前のものを消す。</summary>
    private static void CleanupTemp()
    {
        try
        {
            if (!Directory.Exists(TempRoot)) return;
            foreach (var e in new DirectoryInfo(TempRoot).EnumerateFileSystemInfos())
                if (e.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) ArchiveExtractor.ForceDelete(e.FullName);
        }
        catch { }
    }

    // ------------------------------------------------------------------ アンインストール

    private void RunUninstall(bool quiet)
    {
        bool removeSettings = false;
        if (!quiet)
        {
            if (MessageBox.Show("VeriArc をアンインストールしますか?\n\n右クリックメニュー・関連付け・ショートカットも削除します。",
                                "VeriArc のアンインストール", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            {
                Shutdown();
                return;
            }
            removeSettings = MessageBox.Show("設定 (解凍の動作・最近使った解凍先など) も削除しますか?\n\n「いいえ」を選ぶと、再インストールしたときに同じ設定で使えます。",
                                             "VeriArc のアンインストール", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }
        try
        {
            Installer.Uninstall(removeSettings);
            if (!quiet) MessageBox.Show("VeriArc をアンインストールしました。", "VeriArc のアンインストール", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
        }
        catch (Exception e)
        {
            if (!quiet) MessageBox.Show($"アンインストール中にエラーが発生しました:\n{e.Message}", "VeriArc のアンインストール", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }

    // ------------------------------------------------------------------ 画面の画像保存 (確認用)

    private void RunSnapshot(List<string> paths, Dictionary<string, string> opts)
    {
        string png = paths.FirstOrDefault() ?? "snapshot.png";
        string kind = opts.GetValueOrDefault("window", "main");
        string? arg = paths.Skip(1).FirstOrDefault();
        Window target = kind switch
        {
            "setup" => new SetupWindow(Settings),
            "settings" => new SettingsWindow(Settings) { Tabs = { SelectedIndex = int.TryParse(opts.GetValueOrDefault("tab"), out int t) ? t : 0 } },
            "compress" => new CompressWindow(Settings, paths.Skip(1).ToList()),
            "extract" => new ExtractDialog(Settings, arg ?? "sample.zip"),
            "progress" => new ProgressWindow(Settings, arg != null
                ? [new ExtractJob { Archive = arg, DestDir = paths.Skip(2).FirstOrDefault() ?? Path.GetTempPath(), Options = Settings.ToExtractOptions() }]
                : []),
            _ => new MainWindow(Settings),
        };
        if (target is ProgressWindow pw0) Settings.CloseOnSuccess = false;
        target.WindowStartupLocation = WindowStartupLocation.Manual;
        target.Left = -20000;
        target.Top = -20000;
        target.ShowActivated = false;
        target.ShowInTaskbar = false;
        if (target is ProgressWindow pw) pw.Start(); else target.Show();
        if (target is MainWindow mw && arg != null) mw.LoadArchive(arg);

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(kind is "main" or "progress" ? 2500 : 800) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var root = (FrameworkElement)target.Content;
            var m = root.Margin;
            double cw = root.ActualWidth + m.Left + m.Right, ch = root.ActualHeight + m.Top + m.Bottom;
            var dpi = VisualTreeHelper.GetDpi(root);
            int w = (int)Math.Ceiling(cw * dpi.DpiScaleX), h = (int)Math.Ceiling(ch * dpi.DpiScaleY);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var bg = target.Background ?? Brushes.White;
                dc.DrawRectangle(bg is SolidColorBrush { Color.A: 255 } ? bg : new SolidColorBrush(Color.FromRgb(32, 32, 32)), null, new Rect(0, 0, cw, ch));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(m.Left, m.Top, root.ActualWidth, root.ActualHeight));
            }
            var rtb = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(png)) enc.Save(fs);
            Shutdown();
        };
        timer.Start();
    }
}
