using System.IO.Hashing;
using System.Text;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using VeriArc.SevenZip;

namespace VeriArc.Extraction;

/// <summary>展開元 (7-Zip または予備エンジン) の共通の形。</summary>
internal interface IArchiveSource : IDisposable
{
    string FormatName { get; }
    string EngineName { get; }
    List<ArchiveEntry> Entries { get; }
    IReadOnlyList<string> Volumes { get; }
    string? Password { get; set; }
    bool IsZip { get; }
    /// <summary>0 = 正常終了。</summary>
    int Extract(IReadOnlyList<int> indices, IExtractSink sink, CancellationToken cancel);
}

internal sealed class SevenZipSource(SevenZipArchive arc) : IArchiveSource
{
    public SevenZipArchive Archive => arc;
    public string FormatName => arc.Format.Name;
    public string EngineName => "7-Zip";
    public List<ArchiveEntry> Entries => arc.Entries;
    public IReadOnlyList<string> Volumes => arc.Volumes;
    public string? Password { get => arc.Password; set => arc.Password = value; }
    public bool IsZip => arc.Format.Name.Equals("zip", StringComparison.OrdinalIgnoreCase);
    public int Extract(IReadOnlyList<int> indices, IExtractSink sink, CancellationToken cancel) => arc.Extract(indices, sink, false, cancel);
    public void Dispose() => arc.Dispose();
}

/// <summary>SharpCompress で開いたアーカイブ。7-Zip で開けなかったときに使う。</summary>
internal sealed class SharpCompressSource : IArchiveSource
{
    private readonly IArchive _archive;
    private readonly List<IArchiveEntry> _raw = new();
    private readonly List<string> _volumes;

    public string FormatName { get; }
    public string EngineName => "SharpCompress";
    public List<ArchiveEntry> Entries { get; } = new();
    public IReadOnlyList<string> Volumes => _volumes;
    public string? Password { get; set; }
    public bool IsZip { get; }

    public SharpCompressSource(IReadOnlyList<string> volumes, string? password, int? codePage)
    {
        _volumes = volumes.ToList();
        Password = password;
        var opts = new ReaderOptions { Password = password, LookForHeader = true };
        if (codePage is int cp)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            opts = opts with { ArchiveEncoding = new ArchiveEncoding { Default = Encoding.GetEncoding(cp) } };
        }
        _archive = volumes.Count > 1
            ? ArchiveFactory.OpenArchive(volumes.Select(v => new FileInfo(v)).ToList(), opts)
            : ArchiveFactory.OpenArchive(new FileInfo(volumes[0]), opts);
        FormatName = _archive.Type.ToString();
        IsZip = _archive.Type == ArchiveType.Zip;
        int i = 0;
        foreach (var e in _archive.Entries)
        {
            _raw.Add(e);
            Entries.Add(new ArchiveEntry
            {
                Index = i++,
                Path = (e.Key ?? "").Replace('/', '\\'),
                IsDir = e.IsDirectory,
                Size = (ulong)Math.Max(0, e.Size),
                PackedSize = (ulong)Math.Max(0, e.CompressedSize),
                MTime = e.LastModifiedTime?.ToUniversalTime(),
                Crc = e.Crc != 0 ? (uint)e.Crc : null,
                Encrypted = e.IsEncrypted,
            });
        }
    }

    public int Extract(IReadOnlyList<int> indices, IExtractSink sink, CancellationToken cancel)
    {
        var want = indices.ToHashSet();
        ulong total = (ulong)Entries.Where(e => want.Contains(e.Index)).Sum(e => (long)e.Size), done = 0;
        var buf = new byte[1 << 20];
        for (int i = 0; i < _raw.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (!want.Contains(i)) continue;
            var e = Entries[i];
            var s = sink.OpenEntry(e);
            if (s == null)
            {
                sink.EntryDone(e, OperationResult.OK, 0, 0, false);
                continue;
            }
            var crc = new Crc32();
            long written = 0;
            var result = OperationResult.OK;
            try
            {
                using var src = _raw[i].OpenEntryStream();
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    s.Write(buf, 0, n);
                    crc.Append(buf.AsSpan(0, n));
                    written += n;
                    done += (ulong)n;
                    sink.Progress(done, total);
                }
                if (e.Crc is uint c && crc.GetCurrentHashAsUInt32() != c) result = OperationResult.CrcError;
            }
            catch (OperationCanceledException) { s.Dispose(); throw; }
            catch (CryptographicException) { result = OperationResult.WrongPassword; }
            catch (Exception) { result = written < (long)e.Size ? OperationResult.UnexpectedEnd : OperationResult.DataError; }
            s.Dispose();
            sink.EntryDone(e, result, written, crc.GetCurrentHashAsUInt32(), true);
        }
        return 0;
    }

    public void Dispose() => _archive.Dispose();
}
