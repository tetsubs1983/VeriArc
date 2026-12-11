using System.IO;
using System.Windows;
using Microsoft.Win32;
using VeriArc.Extraction;

namespace VeriArc.Gui;

public partial class ExtractDialog : Window
{
    private readonly AppSettings _settings;
    public string DestDir { get; private set; } = "";
    public ExtractMode Mode { get; private set; }
    public ConflictPolicy Conflict { get; private set; }
    public string? Password { get; private set; }

    public ExtractDialog(AppSettings settings, string archive, string? itemsDescription = null)
    {
        InitializeComponent();
        _settings = settings;
        ArchiveText.Text = itemsDescription ?? Path.GetFileName(archive);
        string dir = Path.GetDirectoryName(Path.GetFullPath(archive))!;
        DestBox.ItemsSource = new[] { dir }.Concat(settings.RecentDestinations).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        DestBox.Text = dir;
        ModeSmart.IsChecked = settings.DefaultMode == ExtractMode.Smart;
        ModeFolder.IsChecked = settings.DefaultMode == ExtractMode.Subfolder;
        ModeHere.IsChecked = settings.DefaultMode == ExtractMode.Here;
        ConflictBox.SelectedIndex = (int)settings.Conflict;
        Loaded += (_, _) => DestBox.Focus();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "解凍先フォルダ", InitialDirectory = Directory.Exists(DestBox.Text) ? DestBox.Text : null };
        if (dlg.ShowDialog(this) == true) DestBox.Text = dlg.FolderName;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string d = DestBox.Text.Trim().Trim('"');
        if (d.Length == 0)
        {
            MessageBox.Show(this, "解凍先フォルダを指定してください。", "VeriArc", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try { d = Path.GetFullPath(d); }
        catch
        {
            MessageBox.Show(this, "解凍先フォルダの指定が正しくありません。", "VeriArc", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DestDir = d;
        Mode = ModeFolder.IsChecked == true ? ExtractMode.Subfolder : ModeHere.IsChecked == true ? ExtractMode.Here : ExtractMode.Smart;
        Conflict = (ConflictPolicy)Math.Max(0, ConflictBox.SelectedIndex);
        Password = PasswordBox.Password.Length > 0 ? PasswordBox.Password : null;
        _settings.AddRecent(d);
        try { _settings.Save(); } catch { }
        DialogResult = true;
    }
}
