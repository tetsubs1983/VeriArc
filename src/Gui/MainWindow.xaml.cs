using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using VeriArc.Extraction;
using VeriArc.Repair;
using VeriArc.SevenZip;

namespace VeriArc.Gui;

/// <summary>アーカイブの中身を表示するウィンドウ (ようこそ画面を兼ねる)。</summary>
public partial class MainWindow : Window
{
    private static readonly Brush FolderBrush = new SolidColorBrush(Color.FromRgb(234, 179, 8));

    private readonly AppSettings _settings;
    private string? _archive;          // 開いているアーカイブ (利用者が指定したパス)
    private string? _password;
    private readonly Dictionary<string, List<Node>> _children = new(StringComparer.OrdinalIgnoreCase);
    private string _folder = "";
    private string _sortKey = "Name";
    private bool _sortAsc = true;
    private Point _dragStart;
    private bool _dragging;

    public MainWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        Drop += OnDrop;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        InputBindings.Add(new KeyBinding(new RelayCommand(() => Open_Click(this, new RoutedEventArgs())), Key.O, ModifierKeys.Control));
        WelcomeHint.Text = ShellIntegration.IsMenuRegistered()
            ? "エクスプローラーの右クリックメニュー (「その他のオプションを確認」の中) からも解凍・圧縮できます。"
            : "設定 → エクスプローラー連携 で、右クリックメニューとダブルクリックでの解凍を有効にできます。";
    }

    // ------------------------------------------------------------------ 開く

    public async void LoadArchive(string path)
    {
        path = Path.GetFullPath(path);
        LoadingPanel.Visibility = Visibility.Visible;
        LoadingText.Text = $"{Path.GetFileName(path)} を読み込んでいます...";
        string? repairedNote = null;
        try
        {
            var info = await Task.Run(() => ReadArchive(path, _archive == path ? _password : null));
            if (info.Repaired) repairedNote = "構造が壊れていたため、修復して表示しています。解凍時にも自動で修復します。";
            _archive = path;
            _password = info.Password;
            BuildTree(info.Entries);
            HeaderTitle.Text = Path.GetFileName(path);
            HeaderSub.Text = Path.GetDirectoryName(path);
            Title = $"{Path.GetFileName(path)} - VeriArc";
            var files = info.Entries.Where(e => !e.IsDir).ToList();
            ulong total = (ulong)files.Sum(e => (long)e.Size), packed = (ulong)info.Entries.Sum(e => (long)e.PackedSize);
            var parts = new List<string> { info.Format, $"{files.Count:N0} ファイル", Format.Bytes((long)total) };
            if (packed > 0 && total > 0) parts.Add($"圧縮率 {100.0 * packed / total:0}%");
            if (info.Solid) parts.Add("ソリッド");
            if (info.Volumes > 1) parts.Add($"分割 {info.Volumes} 個");
            if (info.Entries.Any(e => e.Encrypted) || info.HeadersEncrypted) parts.Add("暗号化");
            if (info.Problem != null) parts.Add("⚠ " + info.Problem);
            if (repairedNote != null) parts.Add("⚠ " + repairedNote);
            if (info.EncodingNote != null) parts.Add(info.EncodingNote);
            StatusText.Text = string.Join("  ・  ", parts);
            WelcomePanel.Visibility = Visibility.Collapsed;
            BrowserPanel.Visibility = Visibility.Visible;
            ExtractButton.IsEnabled = ExtractToButton.IsEnabled = TestButton.IsEnabled = true;
            RepairButton.IsEnabled = ZipRepair.LooksLikeZip(VolumeNames.Resolve(path).OpenPath);
            Navigate("");
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            MessageBox.Show(this, $"「{Path.GetFileName(path)}」を開けませんでした。\n\n{e.Message}", "VeriArc", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            LoadingPanel.Visibility = Visibility.Collapsed;
        }
    }

    private sealed record ArchiveInfo(List<ArchiveEntry> Entries, string Format, bool Solid, int Volumes, bool HeadersEncrypted,
                                      string? Password, string? Problem, string? EncodingNote, bool Repaired);

    private ArchiveInfo ReadArchive(string path, string? password)
    {
        var resolved = VolumeNames.Resolve(path);
        string? encNote = null;
        int? cp = resolved.ConcatParts == null && ZipRepair.LooksLikeZip(resolved.OpenPath) ? ZipRepair.DetectNameCodePage(resolved.OpenPath, out encNote) : null;
        string name = Path.GetFileName(path);
        bool retry = false;
        string openPath = resolved.OpenPath;
        bool repaired = false;
        for (int attempt = 0; ; attempt++)
        {
            bool r0 = retry;
            try
            {
                using var arc = SevenZipArchive.Open(openPath, new OpenOptions
                {
                    ZipCodePage = cp,
                    Password = password,
                    PasswordProvider = r => Dispatcher.Invoke(() => PasswordDialog.Ask(this, name, r0 || r)),
                }, repaired ? null : resolved.ConcatParts);
                var f = arc.ErrorFlags & ~ArchiveErrorFlags.IsNotArc;
                return new ArchiveInfo(arc.Entries.ToList(), arc.Format.Name, arc.IsSolid, arc.Volumes.Count, arc.HeadersEncrypted,
                                       arc.Password ?? password, f != 0 ? ArchiveExtractor.DescribeFlags(f) : null, encNote, repaired);
            }
            catch (ArchiveOpenException e) when (e.WrongPassword && attempt < 4)
            {
                password = null;
                retry = true;
            }
            catch (ArchiveOpenException e) when (e.NotAnArchive && !repaired && resolved.ConcatParts == null && ZipRepair.LooksLikeZip(openPath))
            {
                // 目次が壊れた ZIP → 作り直した一時ファイルで表示する
                string tmp = Path.Combine(App.TempRoot, Guid.NewGuid().ToString("N")[..8] + ".zip");
                Directory.CreateDirectory(App.TempRoot);
                ZipRepair.Rebuild(openPath, tmp);
                openPath = tmp;
                repaired = true;
            }
        }
    }

    private void BuildTree(List<ArchiveEntry> entries)
    {
        _children.Clear();
        var dirs = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        _children[""] = new List<Node>();
        Node EnsureDir(string full)
        {
            if (dirs.TryGetValue(full, out var d)) return d;
            int cut = full.LastIndexOf('\\');
            string parent = cut < 0 ? "" : full[..cut];
            if (parent.Length > 0) EnsureDir(parent);
            d = new Node { Name = full[(cut + 1)..], FullPath = full, IsDir = true };
            dirs[full] = d;
            _children[parent].Add(d);
            _children[full] = new List<Node>();
            return d;
        }
        foreach (var e in entries)
        {
            if (e.IsAltStream) continue;
            string p = string.Join('\\', e.Path.Split('\\', StringSplitOptions.RemoveEmptyEntries));
            if (p.Length == 0) continue;
            if (e.IsDir)
            {
                var d = EnsureDir(p);
                d.MTime = e.MTime;
                continue;
            }
            int cut = p.LastIndexOf('\\');
            string parent = cut < 0 ? "" : p[..cut];
            if (parent.Length > 0) EnsureDir(parent);
            _children[parent].Add(new Node
            {
                Name = p[(cut + 1)..], FullPath = p, Size = e.Size, Packed = e.PackedSize, MTime = e.MTime,
                Crc = e.Crc, Encrypted = e.Encrypted, Method = e.Method,
            });
            // 親フォルダの合計サイズ
            for (string a = parent; a.Length > 0; a = a.Contains('\\') ? a[..a.LastIndexOf('\\')] : "")
            {
                dirs[a].Size += e.Size;
                dirs[a].Packed += e.PackedSize;
                dirs[a].FileCount++;
            }
        }
    }

    // ------------------------------------------------------------------ 一覧

    private void Navigate(string folder)
    {
        if (!_children.ContainsKey(folder)) folder = "";
        _folder = folder;
        FilterBox.Text = "";
        Refresh();
        PathText.Text = Path.GetFileName(_archive) + (folder.Length > 0 ? " › " + folder.Replace("\\", " › ") : "");
        UpButton.IsEnabled = folder.Length > 0;
        if (ItemList.Items.Count > 0) ItemList.SelectedIndex = -1;
    }

    private void Refresh()
    {
        IEnumerable<Node> items = _children.TryGetValue(_folder, out var list) ? list : [];
        string f = FilterBox.Text.Trim();
        if (f.Length > 0) items = items.Where(n => n.Name.Contains(f, StringComparison.OrdinalIgnoreCase));
        Func<Node, object?> key = _sortKey switch
        {
            "サイズ" => n => n.Size,
            "圧縮後" => n => n.Packed,
            "更新日時" => n => n.MTime,
            "CRC" => n => n.Crc,
            "方式" => n => n.Method,
            _ => n => n.Name,
        };
        var dirsFirst = items.OrderBy(n => n.IsDir ? 0 : 1);
        var sorted = _sortAsc ? dirsFirst.ThenBy(key, Comparer<object?>.Create(Compare)) : dirsFirst.ThenByDescending(key, Comparer<object?>.Create(Compare));
        ItemList.ItemsSource = sorted.ToList();
        int n = ItemList.Items.Count;
        SelectionText.Text = $"{n:N0} 項目";
    }

    private static int Compare(object? a, object? b) => (a, b) switch
    {
        (string x, string y) => StringComparer.CurrentCultureIgnoreCase.Compare(x, y),
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        _ => Comparer<object>.Default.Compare(a, b),
    };

    private void Header_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: not null } h) return;
        string k = h.Column.Header as string ?? "名前";
        if (k == "名前") k = "Name";
        if (_sortKey == k) _sortAsc = !_sortAsc;
        else { _sortKey = k; _sortAsc = true; }
        Refresh();
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => Refresh();

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_folder.Length == 0) return;
        string prev = _folder;
        Navigate(_folder.Contains('\\') ? _folder[.._folder.LastIndexOf('\\')] : "");
        var item = ItemList.Items.Cast<Node>().FirstOrDefault(n => n.FullPath.Equals(prev, StringComparison.OrdinalIgnoreCase));
        if (item != null) { ItemList.SelectedItem = item; ItemList.ScrollIntoView(item); }
    }

    private void ItemList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as DependencyObject)?.FindParent<ListViewItem>() == null) return;
        OpenSelected();
    }

    private void ItemList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; }
        else if (e.Key == Key.Back) { Up_Click(this, new RoutedEventArgs()); e.Handled = true; }
    }

    private async void OpenSelected()
    {
        if (ItemList.SelectedItem is not Node n || _archive == null) return;
        if (n.IsDir) { Navigate(n.FullPath); return; }
        // ファイルは一時フォルダに取り出して、関連付けられたアプリで開く
        string tmp = Path.Combine(App.TempRoot, Guid.NewGuid().ToString("N")[..8]);
        var opt = _settings.ToExtractOptions(ExtractMode.Here);
        opt.OnlyPaths = [n.FullPath];
        opt.StripPrefix = _folder;
        opt.Password = _password;
        opt.PasswordProvider = r => Dispatcher.Invoke(() => PasswordDialog.Ask(this, Path.GetFileName(_archive), r));
        Mouse.OverrideCursor = Cursors.AppStarting;
        try
        {
            string archive = _archive;
            var r = await Task.Run(() => ArchiveExtractor.Extract(archive, tmp, opt));
            if (r.Outputs.Count > 0 && File.Exists(r.Outputs[0]))
            {
                _password ??= opt.Password;
                try { ShellUtil.OpenFile(r.Outputs[0]); }
                catch (Exception ex) { MessageBox.Show(this, $"開けませんでした: {ex.Message}", "VeriArc"); }
            }
            else
            {
                string why = r.FatalError ?? r.Failed.FirstOrDefault()?.Reason ?? "取り出せませんでした。";
                MessageBox.Show(this, $"「{n.Name}」を取り出せませんでした。\n\n{why}", "VeriArc", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally { Mouse.OverrideCursor = null; }
    }

    // ---- エクスプローラーへドラッグして取り出す
    private void ItemList_PreviewMouseDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(null);

    private void ItemList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragging || _archive == null || ItemList.SelectedItems.Count == 0) return;
        var d = _dragStart - e.GetPosition(null);
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if ((e.OriginalSource as DependencyObject)?.FindParent<ListViewItem>() == null) return;
        _dragging = true;
        try
        {
            var nodes = ItemList.SelectedItems.Cast<Node>().ToList();
            string tmp = Path.Combine(App.TempRoot, Guid.NewGuid().ToString("N")[..8]);
            var opt = _settings.ToExtractOptions(ExtractMode.Here);
            opt.OnlyPaths = nodes.Select(n => n.FullPath).ToList();
            opt.StripPrefix = _folder;
            opt.Password = _password;
            opt.PasswordProvider = null;   // ドラッグ中はダイアログを出せないので、分かっているパスワードだけ使う
            Mouse.OverrideCursor = Cursors.Wait;
            string archive = _archive;
            var r = Task.Run(() => ArchiveExtractor.Extract(archive, tmp, opt)).GetAwaiter().GetResult();
            Mouse.OverrideCursor = null;
            if (r.Outputs.Count == 0)
            {
                MessageBox.Show(this, "取り出せませんでした。パスワードが必要な場合は、先に「解凍先を指定...」で解凍してください。\n\n" + (r.FatalError ?? ""), "VeriArc");
                return;
            }
            var data = new DataObject(DataFormats.FileDrop, r.Outputs.ToArray());
            DragDrop.DoDragDrop(ItemList, data, DragDropEffects.Copy);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _dragging = false;
        }
    }

    // ------------------------------------------------------------------ ボタン

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "アーカイブを開く",
            Filter = "アーカイブ|" + string.Join(";", ShellIntegration.MenuExtensions.Select(x => "*." + x)) + "|すべてのファイル|*.*",
        };
        if (dlg.ShowDialog(this) == true) LoadArchive(dlg.FileName);
    }

    private (IReadOnlyList<string>? only, string? strip, string desc) Selection()
    {
        var sel = ItemList.SelectedItems.Cast<Node>().ToList();
        if (sel.Count == 0) return (null, null, Path.GetFileName(_archive!));
        return (sel.Select(n => n.FullPath).ToList(), _folder, $"{Path.GetFileName(_archive)} から {sel.Count} 項目");
    }

    private void ExtractHere_Click(object sender, RoutedEventArgs e)
    {
        if (_archive == null) return;
        var (only, strip, _) = Selection();
        var opt = _settings.ToExtractOptions();
        opt.OnlyPaths = only;
        opt.StripPrefix = strip;
        opt.Password = _password;
        App.RunJobs([new ExtractJob { Archive = _archive, DestDir = Path.GetDirectoryName(_archive)!, Options = opt }], this);
    }

    private void ExtractTo_Click(object sender, RoutedEventArgs e)
    {
        if (_archive == null) return;
        var (only, strip, desc) = Selection();
        var dlg = new ExtractDialog(_settings, _archive, desc) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var opt = _settings.ToExtractOptions(dlg.Mode);
        opt.Conflict = dlg.Conflict;
        opt.OnlyPaths = only;
        opt.StripPrefix = strip;
        opt.Password = dlg.Password ?? _password;
        App.RunJobs([new ExtractJob { Archive = _archive, DestDir = dlg.DestDir, Options = opt }], this);
    }

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_archive == null) return;
        App.RunJobs([new TestJob { Archive = _archive, Password = _password }], this);
    }

    private async void Repair_Click(object sender, RoutedEventArgs e)
    {
        if (_archive == null) return;
        string src = VolumeNames.Resolve(_archive).OpenPath;
        var dlg = new SaveFileDialog
        {
            Title = "修復した ZIP の保存先",
            Filter = "ZIP アーカイブ|*.zip",
            FileName = Path.GetFileNameWithoutExtension(src) + " (修復).zip",
            InitialDirectory = Path.GetDirectoryName(src),
        };
        if (dlg.ShowDialog(this) != true) return;
        if (string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(src), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "元のファイルとは別の名前で保存してください。", "VeriArc");
            return;
        }
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var r = await Task.Run(() => ZipRepair.Rebuild(src, dlg.FileName));
            var test = await Task.Run(() => ArchiveTester.Test(dlg.FileName, null, _password));
            Mouse.OverrideCursor = null;
            string msg = $"{r.Entries} 個のファイルを検出して、修復した ZIP を保存しました。\n{dlg.FileName}\n\n" +
                         string.Join("\n", r.Notes) +
                         (test.Failed.Count > 0 ? $"\n\nこのうち {test.Failed.Count} 個はデータ自体が壊れています (解凍時に「壊れたファイルも残す」で部分的に取り出せます)。"
                                                : "\n\nテストの結果、すべてのファイルが正常です。");
            MessageBox.Show(this, msg, "VeriArc - 修復", MessageBoxButton.OK, test.Failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            ShellUtil.SelectInExplorer([dlg.FileName]);
        }
        catch (Exception ex)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(this, $"修復できませんでした。\n\n{ex.Message}", "VeriArc", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Compress_Click(object sender, RoutedEventArgs e) => App.ShowCompress([], this);

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var w = new SettingsWindow(_settings) { Owner = this };
        w.ShowDialog();
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        if (files.Length == 1 && File.Exists(files[0]) && App.LooksLikeArchive(files[0])) LoadArchive(files[0]);
        else App.ShowCompress(files, this);
    }

    // ------------------------------------------------------------------ 表示用

    public sealed class Node : INotifyPropertyChanged
    {
        public string Name { get; init; } = "";
        public string FullPath { get; init; } = "";
        public bool IsDir { get; init; }
        public ulong Size { get; set; }
        public ulong Packed { get; set; }
        public int FileCount { get; set; }
        public DateTime? MTime { get; set; }
        public uint? Crc { get; init; }
        public bool Encrypted { get; init; }
        public string? Method { get; init; }

        public string Glyph => IsDir ? "" : "";
        public Brush? GlyphBrush => IsDir ? FolderBrush : null;
        public string SizeText => IsDir ? (FileCount > 0 ? $"{Format.Bytes((long)Size)}" : "") : Format.Bytes((long)Size);
        public string PackedText => Packed > 0 ? Format.Bytes((long)Packed) : "";
        public string TimeText => MTime?.ToLocalTime().ToString("yyyy/MM/dd HH:mm") ?? "";
        public string CrcText => Crc is uint c ? c.ToString("X8") : "";
        public Visibility LockVisibility => Encrypted ? Visibility.Visible : Visibility.Collapsed;
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }
}

internal sealed class RelayCommand(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run();
}

internal static class VisualTreeExtensions
{
    public static T? FindParent<T>(this DependencyObject d) where T : DependencyObject
    {
        while (d != null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }
}
