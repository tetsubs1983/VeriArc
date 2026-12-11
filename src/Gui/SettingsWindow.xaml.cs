using System.Windows;
using System.Windows.Controls;
using VeriArc.Extraction;
using VeriArc.SevenZip;

namespace VeriArc.Gui;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _target;
    private AppSettings _edit;
    private readonly Dictionary<string, CheckBox> _extChecks = new();

    public SettingsWindow(AppSettings current)
    {
        InitializeComponent();
        _target = current;
        _edit = current.Clone();

        // 関連付けの拡張子
        var registered = ShellIntegration.AssociatedExtensions();
        foreach (var (ext, def) in ShellIntegration.AssociationCandidates)
        {
            var cb = new CheckBox
            {
                Content = "." + ext, MinWidth = 78, Margin = new Thickness(0, 0, 8, 6),
                IsChecked = registered.Count > 0 ? registered.Contains(ext) : def,
            };
            _extChecks[ext] = cb;
            ExtPanel.Children.Add(cb);
        }
        AssocCheck.IsChecked = registered.Count > 0;
        MenuCheck.IsChecked = ShellIntegration.IsMenuRegistered();
        CascadeCheck.IsChecked = _edit.ContextMenuCascade;
        UpdateStatus();

        var ver = typeof(SettingsWindow).Assembly.GetName().Version;
        string sz = "";
        try { SevenZipLibrary.EnsureLoaded(); sz = $"\n7-Zip エンジン: {SevenZipLibrary.Version} ({SevenZipLibrary.Formats.Count} 形式)"; } catch (Exception e) { sz = $"\n7-Zip エンジン: 読み込めません ({e.Message})"; }
        AboutText.Text = $"VeriArc {ver?.ToString(3)}{sz}\n実行ファイル: {Environment.ProcessPath}\n設定ファイル: {AppSettings.FilePath}";
        Bind();
    }

    private void Bind()
    {
        DataContext = null;
        DataContext = _edit;
        DoubleClickBox.SelectedIndex = (int)_edit.DoubleClick;
        ModeBox.SelectedIndex = _edit.DefaultMode switch { ExtractMode.Here => 1, ExtractMode.Subfolder => 2, _ => 0 };
        ConflictBox.SelectedIndex = (int)_edit.Conflict;
        AfterBox.SelectedIndex = (int)_edit.AfterExtract;
        foreach (ComboBoxItem it in FormatBox.Items) if ((string)it.Tag == _edit.DefaultFormat) FormatBox.SelectedItem = it;
        foreach (ComboBoxItem it in LevelBox.Items) if ((string)it.Tag == _edit.DefaultLevel.ToString()) LevelBox.SelectedItem = it;
    }

    private void Collect()
    {
        _edit.DoubleClick = (DoubleClickAction)Math.Max(0, DoubleClickBox.SelectedIndex);
        _edit.DefaultMode = ModeBox.SelectedIndex switch { 1 => ExtractMode.Here, 2 => ExtractMode.Subfolder, _ => ExtractMode.Smart };
        _edit.Conflict = (ConflictPolicy)Math.Max(0, ConflictBox.SelectedIndex);
        _edit.AfterExtract = (AfterExtractAction)Math.Max(0, AfterBox.SelectedIndex);
        if (FormatBox.SelectedItem is ComboBoxItem f) _edit.DefaultFormat = (string)f.Tag;
        if (LevelBox.SelectedItem is ComboBoxItem l) _edit.DefaultLevel = int.Parse((string)l.Tag);
        _edit.ContextMenuCascade = CascadeCheck.IsChecked == true;
    }

    private void UpdateStatus()
    {
        string? elsewhere = ShellIntegration.MenuRegisteredElsewhere();
        MenuStatus.Text = ShellIntegration.IsMenuRegistered() ? "登録済みです。"
            : elsewhere != null ? $"別の場所の VeriArc が登録されています ({elsewhere})。チェックを入れて保存すると、この exe で登録し直します。"
            : "現在は登録されていません。";

        var reg = ShellIntegration.AssociatedExtensions();
        if (reg.Count == 0) { AssocStatus.Text = "現在は関連付けされていません。"; return; }
        var others = ShellIntegration.NotDefault(reg);
        var mine = reg.Where(e => others.All(o => o.Ext != e)).ToList();
        AssocStatus.Text = (mine.Count > 0 ? $"✓ VeriArc で開く: {string.Join(" ", mine.Select(e => "." + e))}" : "") +
            (others.Count > 0 ? (mine.Count > 0 ? "\n" : "") + "✗ 別のアプリで開く: " + string.Join("、", others.Select(o => $".{o.Ext} ({o.App})")) : "");
        MakeDefaultButton.IsEnabled = others.Count > 0;
    }

    private void DefaultApps_Click(object sender, RoutedEventArgs e) => ShellIntegration.OpenDefaultAppsSettings();

    private void MakeDefault_Click(object sender, RoutedEventArgs e)
    {
        var reg = ShellIntegration.AssociatedExtensions();
        ConfirmAndMakeDefault(ShellIntegration.NotDefault(reg), ask: true);
        UpdateStatus();
    }

    /// <summary>他のアプリで開く種類を VeriArc に切り替える。確定できなかったものは Windows の設定画面へ案内する。</summary>
    private bool ConfirmAndMakeDefault(List<(string Ext, string App)> others, bool ask)
    {
        if (others.Count == 0) return true;
        if (ask)
        {
            string list = string.Join("\n", others.Select(o => $"  .{o.Ext}  (現在: {o.App})"));
            if (MessageBox.Show(this, $"次の種類を VeriArc で開くように切り替えます。\n\n{list}\n\nよろしいですか?", "VeriArc - 既定のアプリ",
                                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return false;
        }
        var failed = ShellIntegration.MakeDefault(others.Select(o => o.Ext));
        if (failed.Count > 0 &&
            MessageBox.Show(this, $"次の種類は Windows に保護されているため、VeriArc から切り替えられませんでした:\n{string.Join(" ", failed.Select(x => "." + x))}\n\nWindows の「既定のアプリ」画面を開いて VeriArc を選びますか?",
                            "VeriArc - 既定のアプリ", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            ShellIntegration.OpenDefaultAppsSettings();
        return failed.Count == 0;
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        var recent = _edit.RecentDestinations;
        _edit = new AppSettings { RecentDestinations = recent, AssociatedExtensions = _edit.AssociatedExtensions };
        Bind();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Collect();
        try
        {
            bool wantMenu = MenuCheck.IsChecked == true;
            if (wantMenu) ShellIntegration.RegisterMenu(_edit.ContextMenuCascade, _edit.DefaultFormat);
            else if (ShellIntegration.IsMenuRegistered() || ShellIntegration.MenuRegisteredElsewhere() != null) ShellIntegration.UnregisterMenu();

            var exts = _extChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
            if (AssocCheck.IsChecked == true && exts.Count > 0)
            {
                ShellIntegration.RegisterAssociations(exts);
                _edit.AssociatedExtensions = exts;
            }
            else if (ShellIntegration.AssociatedExtensions().Count > 0)
            {
                ShellIntegration.UnregisterAssociations();
                _edit.AssociatedExtensions = new();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"エクスプローラー連携の登録に失敗しました:\n{ex.Message}", "VeriArc", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try { _edit.Save(); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"設定を保存できませんでした:\n{ex.Message}", "VeriArc", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // 呼び出し元が持っている設定オブジェクトにも反映する
        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite))
            p.SetValue(_target, p.GetValue(_edit));

        if (AssocCheck.IsChecked == true && MakeDefaultCheck.IsChecked == true)
            ConfirmAndMakeDefault(ShellIntegration.NotDefault(_edit.AssociatedExtensions), ask: true);
        DialogResult = true;
    }
}
