namespace VeriArc.Extraction;

public enum ExtractMode
{
    /// <summary>中身がフォルダ 1 つならそのまま、ファイルが散らばっていれば「アーカイブ名」フォルダを作る。</summary>
    Smart,
    /// <summary>解凍先にそのまま展開する。</summary>
    Here,
    /// <summary>常に「アーカイブ名」フォルダを作ってその中へ展開する。</summary>
    Subfolder,
}

public enum ConflictPolicy
{
    /// <summary>既にある場合は「名前 (2)」にする (既存のファイルは触らない)。</summary>
    Rename,
    /// <summary>上書きする。</summary>
    Overwrite,
    /// <summary>既にあるものは解凍しない。</summary>
    Skip,
}

public sealed class ExtractOptions
{
    public ExtractMode Mode { get; set; } = ExtractMode.Smart;
    /// <summary>スマート解凍で中身がファイル 1 つだけなら、フォルダを作らずに置く。</summary>
    public bool SingleFileWithoutFolder { get; set; } = true;
    public ConflictPolicy Conflict { get; set; } = ConflictPolicy.Rename;
    /// <summary>__MACOSX フォルダと .DS_Store を解凍しない。</summary>
    public bool SkipMacJunk { get; set; } = true;
    /// <summary>修復できなかったファイルも、取り出せた部分だけ残す。</summary>
    public bool KeepBrokenFiles { get; set; }
    /// <summary>.tar.gz などは中の .tar まで続けて解凍する。</summary>
    public bool ExtractInnerTar { get; set; } = true;
    /// <summary>失敗した項目を予備エンジンと構造の再構築で取り出し直す。</summary>
    public bool Repair { get; set; } = true;
    public bool RestoreTimestamps { get; set; } = true;
    public bool RestoreAttributes { get; set; } = true;
    /// <summary>ZIP のファイル名の文字コードを自動判定する。</summary>
    public bool DetectEncoding { get; set; } = true;
    /// <summary>ZIP のファイル名の文字コードを指定する (自動判定より優先)。</summary>
    public int? ForceCodePage { get; set; }

    public string? Password { get; set; }
    /// <summary>パスワードの問い合わせ (引数: 前回のものが違っていたら true)。null を返すと中止。</summary>
    public Func<bool, string?>? PasswordProvider { get; set; }

    /// <summary>一部だけ解凍する場合のアーカイブ内パス (フォルダを指定すると中身すべて)。null なら全部。</summary>
    public IReadOnlyList<string>? OnlyPaths { get; set; }
    /// <summary>一部だけ解凍する場合に、取り除くアーカイブ内の親フォルダ (ビューアーで開いているフォルダ)。</summary>
    public string? StripPrefix { get; set; }
    /// <summary>フォルダ名に使う名前 (.tar.gz の中の tar を解凍するときなど)。</summary>
    public string? BaseNameOverride { get; set; }
}

public sealed record EntryIssue(string Path, string Reason);

public sealed class ExtractReport
{
    public string ArchivePath { get; set; } = "";
    public string? FormatName { get; set; }
    /// <summary>読み込んだアーカイブのファイル (分割ならすべて)。解凍後にごみ箱へ移す場合に使う。</summary>
    public List<string> SourceFiles { get; } = new();
    /// <summary>解凍したものが置かれた場所 (作ったフォルダ、またはファイル)。エクスプローラーで選択するため。</summary>
    public List<string> Outputs { get; } = new();
    /// <summary>新しく作ったフォルダ (スマート解凍でサブフォルダを作った場合)。</summary>
    public string? CreatedFolder { get; set; }
    public string DestinationDir { get; set; } = "";
    public int Files { get; set; }
    public int Directories { get; set; }
    public long Bytes { get; set; }
    public List<EntryIssue> Failed { get; } = new();
    public List<EntryIssue> Recovered { get; } = new();
    public List<EntryIssue> Skipped { get; } = new();
    public List<string> Notes { get; } = new();
    public List<string> RepairLog { get; } = new();
    public bool Canceled { get; set; }
    public string? FatalError { get; set; }
    public bool WrongPassword { get; set; }
    public TimeSpan Elapsed { get; set; }

    public bool Success => FatalError == null && !Canceled && Failed.Count == 0;
    public bool HasAttention => !Success || Recovered.Count > 0 || RepairLog.Count > 0;

    public void Merge(ExtractReport inner)
    {
        Outputs.Clear();
        Outputs.AddRange(inner.Outputs);
        CreatedFolder = inner.CreatedFolder;
        Files = inner.Files;
        Directories = inner.Directories;
        Bytes = inner.Bytes;
        Failed.AddRange(inner.Failed);
        Recovered.AddRange(inner.Recovered);
        Skipped.AddRange(inner.Skipped);
        Notes.AddRange(inner.Notes);
        RepairLog.AddRange(inner.RepairLog);
        Canceled |= inner.Canceled;
        FatalError ??= inner.FatalError;
        WrongPassword |= inner.WrongPassword;
        if (inner.FormatName != null) FormatName = $"{FormatName} + {inner.FormatName}";
    }
}

public sealed record ExtractProgress(string Phase, long Completed, long Total, string? Current = null);
