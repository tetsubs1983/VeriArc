using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VeriArc.Compression;

namespace VeriArc.Gui;

public partial class CompressWindow : Window
{
    private readonly AppSettings _settings;
    private readonly List<string> _sources = new();
    private bool _outputEdited;
    public CompressJob? Job { get; private set; }

    public CompressWindow(AppSettings settings, IEnumerable<string> sources)
    {
        InitializeComponent();
        _settings = settings;
        foreach (ComboBoxItem it in FormatBox.Items)
            if ((string)it.Tag == settings.DefaultFormat) FormatBox.SelectedItem = it;
        if (FormatBox.SelectedIndex < 0) FormatBox.SelectedIndex = 0;
        foreach (ComboBoxItem it in LevelBox.Items)
            if ((string)it.Tag == settings.DefaultLevel.ToString()) LevelBox.SelectedItem = it;
        if (LevelBox.SelectedIndex < 0) LevelBox.SelectedIndex = 3;
        EncryptNamesCheck.IsChecked = settings.EncryptNames;
        VerifyCheck.IsChecked = settings.VerifyAfterCompress;
        OutputBox.TextChanged += (_, _) => { if (OutputBox.IsKeyboardFocusWithin) _outputEdited = true; };
        AddSources(sources);
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddSources(files);
        };
        UpdateFormatUi();
    }

    private string Format => (string)((ComboBoxItem)FormatBox.SelectedItem).Tag;

    private void AddSources(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            string full = Path.GetFullPath(p);
            if (!_sources.Contains(full, StringComparer.OrdinalIgnoreCase)) _sources.Add(full);
        }
        SourceList.ItemsSource = _sources.Select(s => new SourceItem(s)).ToList();
        DropHint.Visibility = _sources.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SummaryText.Text = _sources.Count == 0 ? "圧縮するファイルやフォルダを追加してください" : $"{_sources.Count} 個の項目";
        if (!_outputEdited && _sources.Count > 0) OutputBox.Text = ArchiveCreator.SuggestName(_sources, Format);
    }

    private void Format_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (OutputBox == null) return;
        string t = OutputBox.Text.Trim();
        if (t.Length > 0)
        {
            string ext = Path.GetExtension(t).ToLowerInvariant();
            if (ext is ".zip" or ".7z" or ".tar") OutputBox.Text = Path.ChangeExtension(t, "." + Format);
        }
        UpdateFormatUi();
    }

    private void UpdateFormatUi()
    {
        if (PasswordCard == null) return;
        bool tar = Format == "tar";
        PasswordCard.IsEnabled = !tar;
        LevelBox.IsEnabled = !tar;
        EncryptNamesCheck.IsEnabled = Format == "7z";
        PasswordNote.Visibility = Format == "zip" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Title = "圧縮するファイル" };
        if (dlg.ShowDialog(this) == true) AddSources(dlg.FileNames);
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Multiselect = true, Title = "圧縮するフォルダ" };
        if (dlg.ShowDialog(this) == true) AddSources(dlg.FolderNames);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        foreach (var s in SourceList.SelectedItems.Cast<SourceItem>().ToList()) _sources.Remove(s.Full);
        AddSources([]);
    }

    public sealed record SourceItem(string Full)
    {
        public string Name => Path.GetFileName(Full.TrimEnd('\\')) is { Length: > 0 } n ? n : Full;
        public string Parent => Path.GetDirectoryName(Full.TrimEnd('\\')) ?? "";
        public string Glyph => Directory.Exists(Full) ? "" : "";
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "作成するアーカイブ",
            Filter = Format switch { "7z" => "7z アーカイブ|*.7z", "tar" => "tar アーカイブ|*.tar", _ => "ZIP アーカイブ|*.zip" },
            FileName = Path.GetFileName(OutputBox.Text),
            InitialDirectory = Path.GetDirectoryName(OutputBox.Text),
            OverwritePrompt = false,
        };
        if (dlg.ShowDialog(this) == true)
        {
            OutputBox.Text = dlg.FileName;
            _outputEdited = true;
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_sources.Count == 0)
        {
            MessageBox.Show(this, "圧縮するファイルやフォルダを追加してください。", "VeriArc", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string output = OutputBox.Text.Trim().Trim('"');
        if (output.Length == 0) { MessageBox.Show(this, "作成するアーカイブの名前を指定してください。", "VeriArc"); return; }
        if (!Path.HasExtension(output)) output += "." + Format;
        try { output = Path.GetFullPath(output); }
        catch { MessageBox.Show(this, "アーカイブの名前が正しくありません。", "VeriArc"); return; }

        string? password = null;
        if (Format != "tar" && Password1.Password.Length > 0)
        {
            if (Password1.Password != Password2.Password)
            {
                MessageBox.Show(this, "確認用のパスワードが一致しません。", "VeriArc", MessageBoxButton.OK, MessageBoxImage.Warning);
                Password2.Focus();
                return;
            }
            password = Password1.Password;
        }
        if (File.Exists(output))
        {
            var r = MessageBox.Show(this, $"「{Path.GetFileName(output)}」は既にあります。\n\nはい: 上書きする\nいいえ: 別の名前 (番号付き) で作る",
                                    "VeriArc", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) return;
            _overwrite = r == MessageBoxResult.Yes;
        }

        int level = int.Parse((string)((ComboBoxItem)LevelBox.SelectedItem).Tag);
        Job = new CompressJob
        {
            Output = output,
            Sources = _sources.ToList(),
            Options = new CompressOptions
            {
                Format = Format,
                Level = level,
                Password = password,
                EncryptNames = EncryptNamesCheck.IsChecked == true,
                Verify = VerifyCheck.IsChecked == true,
                Overwrite = _overwrite,
            },
        };
        // 既定の形式・レベルは設定画面で決める (右クリックの「VeriArc で圧縮」もそれを使う)。ここでの選択は今回だけ
        DialogResult = true;
    }

    private bool _overwrite;
}
