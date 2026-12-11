using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using VeriArc.Compression;
using VeriArc.Extraction;

namespace VeriArc.Gui;

public enum DoubleClickAction { ExtractHere, OpenViewer }
public enum AfterExtractAction { None, SelectInExplorer, OpenFolder }

/// <summary>ユーザー設定。%APPDATA%\VeriArc\settings.json に保存する。</summary>
public sealed class AppSettings
{
    // ---- 解凍
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DoubleClickAction DoubleClick { get; set; } = DoubleClickAction.ExtractHere;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ExtractMode DefaultMode { get; set; } = ExtractMode.Smart;
    public bool SingleFileWithoutFolder { get; set; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ConflictPolicy Conflict { get; set; } = ConflictPolicy.Rename;
    public bool SkipMacJunk { get; set; } = true;
    public bool ExtractInnerTar { get; set; } = true;
    public bool AutoRepair { get; set; } = true;
    public bool KeepBrokenFiles { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AfterExtractAction AfterExtract { get; set; } = AfterExtractAction.SelectInExplorer;
    public bool CloseOnSuccess { get; set; } = true;
    public bool RecycleArchiveAfterExtract { get; set; }

    // ---- 圧縮
    public string DefaultFormat { get; set; } = "zip";
    public int DefaultLevel { get; set; } = 5;
    public bool VerifyAfterCompress { get; set; } = true;
    public bool EncryptNames { get; set; } = true;

    // ---- エクスプローラー連携
    public bool ContextMenuCascade { get; set; } = true;
    public List<string> AssociatedExtensions { get; set; } = new();

    public List<string> RecentDestinations { get; set; } = new();

    [JsonIgnore] public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VeriArc");
    [JsonIgnore] public static string FilePath => Path.Combine(Dir, "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch { /* 壊れた設定は既定値で起動 */ }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json), Json)!;

    public void AddRecent(string dest)
    {
        RecentDestinations.RemoveAll(d => string.Equals(d, dest, StringComparison.OrdinalIgnoreCase));
        RecentDestinations.Insert(0, dest);
        if (RecentDestinations.Count > 10) RecentDestinations.RemoveRange(10, RecentDestinations.Count - 10);
    }

    public ExtractOptions ToExtractOptions(ExtractMode? mode = null) => new()
    {
        Mode = mode ?? DefaultMode,
        SingleFileWithoutFolder = SingleFileWithoutFolder,
        Conflict = Conflict,
        SkipMacJunk = SkipMacJunk,
        ExtractInnerTar = ExtractInnerTar,
        Repair = AutoRepair,
        KeepBrokenFiles = KeepBrokenFiles,
    };

    public CompressOptions ToCompressOptions(string? format = null) => new()
    {
        Format = format ?? DefaultFormat,
        Level = DefaultLevel,
        Verify = VerifyAfterCompress,
        EncryptNames = EncryptNames,
    };
}
