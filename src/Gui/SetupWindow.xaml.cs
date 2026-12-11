using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace VeriArc.Gui;

/// <summary>インストーラーの画面 (VeriArc-Setup.exe として起動したとき)。</summary>
public partial class SetupWindow : Window
{
    private readonly AppSettings _settings;
    private string? _installedExe;
    private bool _busy;

    public SetupWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        var exts = settings.AssociatedExtensions.Count > 0
            ? settings.AssociatedExtensions
            : ShellIntegration.AssociationCandidates.Where(c => c.Default).Select(c => c.Ext).ToList();
        ExtText.Text = "対象: " + string.Join(" ", exts.Select(e => "." + e));
        _exts = exts;

        if (Installer.Installed() is { } cur)
        {
            // 以前の版の既定 (ユーザーフォルダ) に入っていたものは Program Files へ移す。自分で選んだ場所はそのまま
            bool oldDefault = string.Equals(Path.GetFullPath(cur.Dir).TrimEnd('\\'), Installer.OldPerUserDir, StringComparison.OrdinalIgnoreCase);
            DirBox.Text = oldDefault ? Installer.DefaultDir : cur.Dir;
            if (oldDefault) DirNote.Text = $"以前のインストール先 ({cur.Dir}) から移動し、古いファイルは削除します。" + "\n" + DirNote.Text;
            HeadTitle.Text = $"VeriArc を {Installer.Version} に更新";
            HeadSub.Text = $"インストール済みの版: {cur.Version}  →  この版: {Installer.Version}";
            InstallButtonText.Text = "更新";
            MenuCheck.IsChecked = ShellIntegration.IsMenuRegistered() || ShellIntegration.MenuRegisteredElsewhere() != null;
            AssocCheck.IsChecked = ShellIntegration.AssociatedExtensions().Count > 0;
        }
        else
        {
            DirBox.Text = Installer.DefaultDir;
            HeadSub.Text += $"  (版 {Installer.Version})";
        }
    }

    private readonly List<string> _exts;

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "インストール先" };
        if (dlg.ShowDialog(this) == true)
            DirBox.Text = Path.GetFileName(dlg.FolderName).Equals("VeriArc", StringComparison.OrdinalIgnoreCase) ? dlg.FolderName : Path.Combine(dlg.FolderName, "VeriArc");
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        string dir;
        try { dir = Path.GetFullPath(DirBox.Text.Trim().Trim('"')); }
        catch
        {
            MessageBox.Show(this, "インストール先の指定が正しくありません。", "VeriArc セットアップ", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // インストール先の VeriArc が動いていると上書きできない
        var running = Installer.RunningInstances(dir);
        if (running.Count > 0)
        {
            if (MessageBox.Show(this, "インストール先の VeriArc が実行中です。終了してから続けますか?\n\n(「OK」で VeriArc を終了します。処理中の解凍・圧縮は中止されます)",
                                "VeriArc セットアップ", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            foreach (var p in running)
            {
                try { p.CloseMainWindow(); if (!p.WaitForExit(3000)) p.Kill(); } catch { }
            }
        }

        var opt = new Installer.Options
        {
            Dir = dir,
            StartMenu = StartMenuCheck.IsChecked == true,
            Desktop = DesktopCheck.IsChecked == true,
            ContextMenu = MenuCheck.IsChecked == true,
            Associate = AssocCheck.IsChecked == true,
            MakeDefault = MakeDefaultCheck.IsChecked == true,
            Extensions = _exts,
        };

        OptionsPage.Visibility = Visibility.Collapsed;
        ProgressPage.Visibility = Visibility.Visible;
        InstallButton.Visibility = Visibility.Collapsed;
        CancelButton.IsEnabled = false;
        _busy = true;
        try
        {
            // レジストリ・COM (ショートカット) を使うので STA の UI スレッドで順に実行する (処理は数秒以内)
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            _installedExe = Installer.Install(opt, _settings, msg =>
            {
                LogBox.AppendText(msg + "\n");
                Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            });
            LogBox.AppendText("完了しました。\n");
            if (opt.Associate)
            {
                var notDefault = ShellIntegration.NotDefault(opt.Extensions);
                if (notDefault.Count > 0)
                    LogBox.AppendText("次の種類は別のアプリで開きます (VeriArc の設定 → エクスプローラー連携 で変更できます): " +
                                      string.Join("、", notDefault.Select(n => $".{n.Ext} ({n.App})")) + "\n");
            }
            StateGlyph.Text = "";
            StateTitle.Text = "インストールが完了しました";
            LaunchCheck.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            StateGlyph.Text = "";
            StateTitle.Text = "インストールできませんでした";
            LogBox.AppendText("\nエラー: " + ex.Message + "\n");
        }
        finally
        {
            _busy = false;
            Bar.IsIndeterminate = false;
            Bar.Value = 100;
            FinishButton.Visibility = Visibility.Visible;
            FinishButton.Focus();
        }
    }

    private void Finish_Click(object sender, RoutedEventArgs e)
    {
        if (_installedExe != null && LaunchCheck.IsChecked == true)
        {
            try { Process.Start(new ProcessStartInfo(_installedExe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(_installedExe) }); } catch { }
        }
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy) Close();
    }
}
