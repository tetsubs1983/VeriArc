using System.ComponentModel;
using System.IO;
using System.Media;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using VeriArc.Compression;
using VeriArc.Extraction;

namespace VeriArc.Gui;

/// <summary>
/// 解凍・テスト・圧縮を順番に実行して進捗と結果を表示するウィンドウ。
/// ダブルクリックでの解凍では、すぐ終わる場合にウィンドウがちらつかないよう、少し待ってから表示する。
/// </summary>
public partial class ProgressWindow : Window
{
    private static readonly Brush Green = new SolidColorBrush(Color.FromRgb(22, 163, 74));
    private static readonly Brush Amber = new SolidColorBrush(Color.FromRgb(217, 119, 6));
    private static readonly Brush Red = new SolidColorBrush(Color.FromRgb(220, 38, 38));

    private readonly AppSettings _settings;
    private readonly List<Job> _jobs;
    private readonly CancellationTokenSource _cts = new();
    private readonly int _showDelayMs;
    private bool _running, _closeWhenDone;
    private DateTime _jobStart;
    private long _speedBytes;
    private DateTime _speedTime;
    private double _speed;
    private string? _openTarget;
    private bool _openSelect;

    public ProgressWindow(AppSettings settings, IEnumerable<Job> jobs, int showDelayMs = 0)
    {
        InitializeComponent();
        _settings = settings;
        _jobs = jobs.ToList();
        _showDelayMs = showDelayMs;
        Closing += OnClosing;
    }

    public async void Start()
    {
        if (_showDelayMs <= 0) Show();
        else
        {
            // 表示前でも所有ウィンドウとして使えるようにハンドルだけ作っておく
            new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_showDelayMs) };
            t.Tick += (_, _) => { t.Stop(); if (_running) EnsureShown(); };
            t.Start();
        }
        await RunAll();
    }

    private void EnsureShown()
    {
        if (!IsVisible) Show();
    }

    private async Task RunAll()
    {
        _running = true;
        var results = new List<ResultItem>();
        var selectTargets = new List<string>();
        bool allClean = true, anyTest = false;
        for (int i = 0; i < _jobs.Count; i++)
        {
            if (_cts.IsCancellationRequested) break;
            var job = _jobs[i];
            CounterText.Text = _jobs.Count > 1 ? $"{i + 1} / {_jobs.Count}" : "";
            NameText.Text = job.Name;
            TitleText.Text = job.Title + "中";
            Title = $"{job.Title}中 - {job.Name} - VeriArc";
            PhaseGlyph.Text = job is CompressJob ? "" : job is TestJob ? "" : "";
            Progress.IsIndeterminate = true;
            Taskbar.ProgressState = TaskbarItemProgressState.Indeterminate;
            PercentText.Text = "";
            _jobStart = _speedTime = DateTime.UtcNow;
            _speedBytes = 0;
            _speed = 0;

            ResultItem item;
            switch (job)
            {
                case ExtractJob ej:
                {
                    ej.Options.PasswordProvider = retry => AskPassword(ej.Name, retry);
                    var prog = new Progress<ExtractProgress>(p => OnProgress(p.Phase, p.Completed, p.Total, p.Current));
                    var r = await Task.Run(() => ArchiveExtractor.Extract(ej.Archive, ej.DestDir, ej.Options, prog, _cts.Token));
                    ej.Report = r;
                    if (r.Success && _settings.RecycleArchiveAfterExtract && r.SourceFiles.Count > 0)
                    {
                        if (ShellUtil.Recycle(r.SourceFiles)) r.Notes.Add("アーカイブをごみ箱へ移しました。");
                        else r.Notes.Add("アーカイブをごみ箱へ移せませんでした。");
                    }
                    if (r.Success) selectTargets.AddRange(r.Outputs);
                    item = ResultItem.FromExtract(r, test: false);
                    if (r.HasAttention || !r.Success) allClean = false;
                    _openTarget ??= r.Outputs.FirstOrDefault() ?? (r.Success ? r.DestinationDir : null);
                    break;
                }
                case TestJob tj:
                {
                    anyTest = true;
                    var prog = new Progress<ExtractProgress>(p => OnProgress(p.Phase, p.Completed, p.Total, p.Current));
                    var r = await Task.Run(() => ArchiveTester.Test(tj.Archive, retry => AskPassword(tj.Name, retry), tj.Password, prog, _cts.Token));
                    tj.Report = r;
                    item = ResultItem.FromExtract(r, test: true);
                    if (!r.Success) allClean = false;
                    break;
                }
                case CompressJob cj:
                {
                    var prog = new Progress<CompressProgress>(p => OnProgress(p.Phase, p.Completed, p.Total, p.Current));
                    var r = await Task.Run(() => ArchiveCreator.Create(cj.Output, cj.Sources, cj.Options, prog, _cts.Token));
                    cj.Report = r;
                    item = ResultItem.FromCompress(r, cj.Name);
                    if (!r.Success || r.Warnings.Count > 0) allClean = false;
                    if (r.Success) { selectTargets.Add(r.OutputPath); _openTarget ??= r.OutputPath; }
                    break;
                }
                default: continue;
            }
            results.Add(item);
        }
        _running = false;
        Taskbar.ProgressState = TaskbarItemProgressState.None;
        bool canceled = _cts.IsCancellationRequested;

        if (_closeWhenDone) { Close(); return; }

        // すべて問題なく終わった → 設定どおりにエクスプローラーで表示して閉じる
        if (allClean && !canceled && !anyTest && _settings.CloseOnSuccess)
        {
            DoAfterAction(selectTargets);
            Close();
            return;
        }

        EnsureShown();
        if (!allClean || canceled) SystemSounds.Exclamation.Play();
        ShowResults(results, canceled);
        if (allClean && !canceled && !anyTest) DoAfterAction(selectTargets);
    }

    private void DoAfterAction(List<string> targets)
    {
        if (targets.Count == 0) return;
        bool compressOnly = _jobs.All(j => j is CompressJob);
        try
        {
            switch (_settings.AfterExtract)
            {
                case AfterExtractAction.SelectInExplorer when !compressOnly:
                    foreach (var g in targets.GroupBy(t => Path.GetDirectoryName(t.TrimEnd('\\')), StringComparer.OrdinalIgnoreCase))
                        ShellUtil.SelectInExplorer(g.ToList());
                    break;
                case AfterExtractAction.OpenFolder when !compressOnly:
                    string t0 = targets[0];
                    ShellUtil.OpenFolder(Directory.Exists(t0) ? t0 : Path.GetDirectoryName(t0)!);
                    break;
            }
        }
        catch { }
    }

    private void ShowResults(List<ResultItem> results, bool canceled)
    {
        PhaseGlyph.Text = results.All(r => r.Ok) && !canceled ? "" : "";
        PhaseGlyph.Foreground = results.All(r => r.Ok) && !canceled ? Green : Amber;
        TitleText.Text = canceled ? "中止しました" : results.All(r => r.Ok) ? "完了しました" : "問題がありました";
        Title = $"{TitleText.Text} - VeriArc";
        NameText.Text = _jobs.Count == 1 ? _jobs[0].Name : $"{results.Count} 件の処理";
        CounterText.Text = "";
        Progress.IsIndeterminate = false;
        Progress.Value = canceled ? Progress.Value : 1000;
        PercentText.Text = canceled ? "" : "100%";
        PhaseText.Text = "";
        StatsText.Text = "";
        ResultList.ItemsSource = results;
        ResultScroll.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Collapsed;
        CloseButton.Visibility = Visibility.Visible;
        CloseButton.Focus();
        if (_openTarget != null && (Directory.Exists(_openTarget) || File.Exists(_openTarget)))
        {
            OpenButton.Visibility = Visibility.Visible;
            OpenButtonText.Text = Directory.Exists(_openTarget) ? "フォルダを開く" : "エクスプローラーで表示";
            _openSelect = File.Exists(_openTarget);
        }
    }

    private void OnProgress(string phase, long completed, long total, string? current)
    {
        if (total > 0)
        {
            Progress.IsIndeterminate = false;
            double ratio = Math.Clamp((double)completed / total, 0, 1);
            Progress.Value = ratio * 1000;
            PercentText.Text = $"{ratio * 100:0}%";
            Taskbar.ProgressState = TaskbarItemProgressState.Normal;
            Taskbar.ProgressValue = ratio;
            var now = DateTime.UtcNow;
            double dt = (now - _speedTime).TotalSeconds;
            if (dt >= 0.5)
            {
                double inst = Math.Max(0, completed - _speedBytes) / dt;
                _speed = _speed == 0 ? inst : _speed * 0.6 + inst * 0.4;
                _speedBytes = completed;
                _speedTime = now;
            }
            string eta = _speed > 0 && completed < total ? $" ・ 残り約 {Format.Duration(TimeSpan.FromSeconds((total - completed) / _speed))}" : "";
            StatsText.Text = $"{Format.Bytes(completed)} / {Format.Bytes(total)} ・ {Format.Bytes((long)_speed)}/秒{eta} ・ 経過 {Format.Duration(DateTime.UtcNow - _jobStart)}";
        }
        PhaseText.Text = current != null ? $"{phase}: {current}" : phase;
    }

    private string? AskPassword(string name, bool retry) =>
        Dispatcher.Invoke(() =>
        {
            EnsureShown();
            return PasswordDialog.Ask(this, name, retry);
        });

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cts.Cancel();
        CancelButton.IsEnabled = false;
        CancelButton.Content = "中止しています...";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_openTarget == null) return;
        if (_openSelect) ShellUtil.SelectInExplorer([_openTarget]);
        else ShellUtil.OpenFolder(_openTarget);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_running) return;
        // 処理中に閉じる → 中止して、片付けが終わってから閉じる
        e.Cancel = true;
        _closeWhenDone = true;
        Cancel_Click(this, new RoutedEventArgs());
    }

    // ------------------------------------------------------------------ 結果の表示用

    public sealed class ResultItem
    {
        public bool Ok { get; init; }
        public string Glyph { get; init; } = "";
        public Brush GlyphBrush { get; init; } = Green;
        public string Headline { get; init; } = "";
        public string Detail { get; init; } = "";
        public string IssuesHeader { get; init; } = "";
        public string IssuesText { get; init; } = "";
        public bool ExpandIssues { get; init; }
        public Visibility IssuesVisibility => IssuesText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string NotesText { get; init; } = "";
        public Visibility NotesVisibility => NotesText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        public static ResultItem FromExtract(ExtractReport r, bool test)
        {
            string name = Path.GetFileName(r.ArchivePath);
            string verb = test ? "テスト" : "解凍";
            var issues = new StringBuilder();
            foreach (var f in r.Failed) issues.AppendLine($"✗ {f.Path}\n    {f.Reason}");
            foreach (var f in r.Recovered) issues.AppendLine($"✓ {f.Path}\n    {f.Reason}");
            foreach (var f in r.Skipped.Take(200)) issues.AppendLine($"– {f.Path}\n    {f.Reason}");
            var notes = new StringBuilder();
            if (r.FormatName != null) notes.AppendLine($"形式: {r.FormatName}");
            foreach (var n in r.Notes) notes.AppendLine(n);
            if (r.RepairLog.Count > 0)
            {
                notes.AppendLine();
                notes.AppendLine("修復の記録:");
                foreach (var n in r.RepairLog) notes.AppendLine("  " + n);
            }
            string stats = $"{r.Files:N0} ファイル ({Format.Bytes(r.Bytes)})、{Format.Duration(r.Elapsed)}";
            string where = r.Outputs.Count == 1 ? $"\n→ {r.Outputs[0]}" : r.Outputs.Count > 1 ? $"\n→ {r.DestinationDir} ({r.Outputs.Count} 項目)" : "";

            if (r.Canceled)
                return new ResultItem { Ok = false, Glyph = "", GlyphBrush = Amber, Headline = $"{name}: 中止しました", NotesText = notes.ToString().Trim() };
            if (r.FatalError != null)
                return new ResultItem
                {
                    Ok = false, Glyph = "", GlyphBrush = Red,
                    Headline = r.WrongPassword ? $"{name}: パスワードが違います" : $"{name}: {verb}できませんでした",
                    Detail = r.FatalError, NotesText = notes.ToString().Trim(),
                };
            if (r.Failed.Count > 0)
                return new ResultItem
                {
                    Ok = false, Glyph = "", GlyphBrush = Red,
                    Headline = r.WrongPassword ? $"{name}: パスワードが違う可能性があります" : test
                        ? $"{name}: {r.Failed.Count} 個のファイルに問題があります"
                        : $"{name}: {r.Failed.Count} 個のファイルを解凍できませんでした",
                    Detail = (test ? $"正常: {stats}" : $"解凍できたもの: {stats}") + where + (r.Recovered.Count > 0 ? $"\n自動修復: {r.Recovered.Count} 個" : ""),
                    IssuesHeader = $"問題のあるファイル ({r.Failed.Count})", IssuesText = issues.ToString().TrimEnd(), ExpandIssues = true,
                    NotesText = notes.ToString().Trim(),
                };
            return new ResultItem
            {
                Ok = true,
                Glyph = r.Recovered.Count > 0 || r.RepairLog.Count > 0 ? "" : "",
                GlyphBrush = r.Recovered.Count > 0 || r.RepairLog.Count > 0 ? Amber : Green,
                Headline = r.Recovered.Count > 0 ? $"{name}: {verb}しました ({r.Recovered.Count} 個を自動修復)"
                         : test ? $"{name}: 問題ありません" : $"{name}: {verb}しました",
                Detail = stats + where,
                IssuesHeader = r.Recovered.Count > 0 ? $"修復・スキップした項目" : $"スキップした項目 ({r.Skipped.Count})",
                IssuesText = issues.ToString().TrimEnd(),
                NotesText = notes.ToString().Trim(),
            };
        }

        public static ResultItem FromCompress(CompressReport r, string name)
        {
            var notes = string.Join("\n", r.Warnings);
            if (r.Canceled)
                return new ResultItem { Ok = false, Glyph = "", GlyphBrush = Amber, Headline = $"{name}: 中止しました" };
            if (r.Error != null)
                return new ResultItem { Ok = false, Glyph = "", GlyphBrush = Red, Headline = $"{name}: 圧縮できませんでした", Detail = r.Error, NotesText = notes };
            double ratio = r.InputBytes > 0 ? 100.0 * r.OutputBytes / r.InputBytes : 100;
            return new ResultItem
            {
                Ok = true, Glyph = "", GlyphBrush = r.Warnings.Count > 0 ? Amber : Green,
                Headline = $"{Path.GetFileName(r.OutputPath)}: 作成しました" + (r.Verified ? " (検証済み)" : ""),
                Detail = $"{r.Files:N0} ファイル、{Format.Bytes(r.InputBytes)} → {Format.Bytes(r.OutputBytes)} ({ratio:0}%)、{Format.Duration(r.Elapsed)}\n→ {r.OutputPath}" +
                         (r.Verified ? "\n作成後に全ファイルを展開し、元ファイルと内容が一致することを確認しました。" : ""),
                NotesText = notes,
            };
        }
    }
}
