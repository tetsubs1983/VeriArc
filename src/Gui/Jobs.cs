using System.IO;
using VeriArc.Compression;
using VeriArc.Extraction;

namespace VeriArc.Gui;

/// <summary>進捗ウィンドウで順番に実行する処理。</summary>
public abstract class Job
{
    public abstract string Title { get; }
    public abstract string Name { get; }
}

public sealed class ExtractJob : Job
{
    public required string Archive { get; init; }
    public required string DestDir { get; init; }
    public required ExtractOptions Options { get; init; }
    public override string Title => "解凍";
    public override string Name => Path.GetFileName(Archive);
    public ExtractReport? Report { get; set; }
}

public sealed class TestJob : Job
{
    public required string Archive { get; init; }
    public string? Password { get; init; }
    public override string Title => "テスト";
    public override string Name => Path.GetFileName(Archive);
    public ExtractReport? Report { get; set; }
}

public sealed class CompressJob : Job
{
    public required string Output { get; init; }
    public required IReadOnlyList<string> Sources { get; init; }
    public required CompressOptions Options { get; init; }
    public override string Title => "圧縮";
    public override string Name => Path.GetFileName(Output);
    public CompressReport? Report { get; set; }
}
