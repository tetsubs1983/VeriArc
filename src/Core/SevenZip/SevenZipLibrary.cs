using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace VeriArc.SevenZip;

/// <summary>7z.dll が扱える形式 1 つ分の情報。</summary>
public sealed class ArchiveFormat
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public Guid ClassId { get; init; }
    public string[] Extensions { get; init; } = [];
    public bool CanUpdate { get; init; }
    public List<byte[]> Signatures { get; init; } = new();
    public int SignatureOffset { get; init; }
    public uint Flags { get; init; }
    public override string ToString() => Name;
}

/// <summary>
/// 7z.dll の読み込みと形式一覧。
/// 実行ファイルと同じフォルダ (または x64\) の 7z.dll を優先し、無ければ埋め込みリソースを
/// %LOCALAPPDATA%\VeriArc\bin に展開して使う (単一ファイル配布用)。
/// </summary>
public static unsafe class SevenZipLibrary
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateObjectFn(ref Guid clsid, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object? obj);

    private static readonly object Gate = new();
    private static IntPtr _handle;
    private static CreateObjectFn? _createObject;
    private static List<ArchiveFormat>? _formats;

    public static string? LoadedPath { get; private set; }
    public static string? Version { get; private set; }

    public static IReadOnlyList<ArchiveFormat> Formats
    {
        get { EnsureLoaded(); return _formats!; }
    }

    public static ArchiveFormat? FindFormat(string name) =>
        Formats.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    public static void EnsureLoaded()
    {
        if (_formats != null) return;
        lock (Gate)
        {
            if (_formats != null) return;
            string path = LocateDll();
            _handle = NativeLibrary.Load(path);
            LoadedPath = path;
            try { Version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion; } catch { }
            _createObject = Marshal.GetDelegateForFunctionPointer<CreateObjectFn>(NativeLibrary.GetExport(_handle, "CreateObject"));
            _formats = ReadFormats();
        }
    }

    private static string LocateDll()
    {
        string baseDir = AppContext.BaseDirectory;
        string arch = RuntimeInformation.ProcessArchitecture == Architecture.X86 ? "x86" : "x64";
        foreach (var cand in new[] { Path.Combine(baseDir, "7z.dll"), Path.Combine(baseDir, arch, "7z.dll") })
            if (File.Exists(cand)) return cand;

        // 埋め込みリソースから展開 (内容のハッシュでフォルダを分けるので、版が変わっても衝突しない)
        var asm = typeof(SevenZipLibrary).Assembly;
        using var res = asm.GetManifestResourceStream($"VeriArc.7z.{arch}.dll")
                        ?? throw new FileNotFoundException("7z.dll が見つかりません。実行ファイルと同じフォルダに置いてください。");
        var bytes = new byte[res.Length];
        res.ReadExactly(bytes);
        string hash = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VeriArc", "bin", hash);
        string dst = Path.Combine(dir, "7z.dll");
        if (!File.Exists(dst) || new FileInfo(dst).Length != bytes.Length)
        {
            Directory.CreateDirectory(dir);
            string tmp = dst + "." + Environment.ProcessId + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            try { File.Move(tmp, dst, overwrite: true); }
            catch (IOException) { File.Delete(tmp); }   // 別プロセスが同時に展開して使用中
        }
        return dst;
    }

    private static List<ArchiveFormat> ReadFormats()
    {
        var getNum = (delegate* unmanaged[Stdcall]<uint*, int>)NativeLibrary.GetExport(_handle, "GetNumberOfFormats");
        var getProp = (delegate* unmanaged[Stdcall]<uint, uint, IntPtr, int>)NativeLibrary.GetExport(_handle, "GetHandlerProperty2");
        uint n;
        Marshal.ThrowExceptionForHR(getNum(&n));
        var list = new List<ArchiveFormat>();
        IntPtr pv = PropVariant.Alloc();
        try
        {
            for (uint i = 0; i < n; i++)
            {
                object? Get(uint id)
                {
                    PropVariant.Clear(pv);
                    return getProp(i, id, pv) == 0 ? PropVariant.Read(pv) : null;
                }
                byte[]? GetBytes(uint id)
                {
                    PropVariant.Clear(pv);
                    return getProp(i, id, pv) == 0 ? PropVariant.ReadBstrBytes(pv) : null;
                }

                var clsid = GetBytes(HandlerPropId.ClassId);
                if (clsid is not { Length: 16 }) continue;
                var sigs = new List<byte[]>();
                if (GetBytes(HandlerPropId.Signature) is { Length: > 0 } sig) sigs.Add(sig);
                if (GetBytes(HandlerPropId.MultiSignature) is { Length: > 0 } multi)
                {
                    // 形式: [長さ 1 バイト][シグネチャ] の繰り返し
                    for (int p = 0; p < multi.Length;)
                    {
                        int len = multi[p++];
                        if (len == 0 || p + len > multi.Length) break;
                        sigs.Add(multi[p..(p + len)]);
                        p += len;
                    }
                }
                list.Add(new ArchiveFormat
                {
                    Index = (int)i,
                    Name = Get(HandlerPropId.Name) as string ?? "",
                    ClassId = new Guid(clsid),
                    Extensions = (Get(HandlerPropId.Extension) as string ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    CanUpdate = Get(HandlerPropId.Update) is true,
                    Signatures = sigs,
                    SignatureOffset = Get(HandlerPropId.SignatureOffset) is ulong off ? (int)off : 0,
                    Flags = Get(HandlerPropId.Flags) is ulong fl ? (uint)fl : 0,
                });
            }
        }
        finally { PropVariant.Free(pv); }
        return list;
    }

    internal static IInArchive CreateInArchive(ArchiveFormat format)
    {
        EnsureLoaded();
        Guid clsid = format.ClassId, iid = typeof(IInArchive).GUID;
        int hr = _createObject!(ref clsid, ref iid, out object? obj);
        if (hr != 0 || obj == null) Marshal.ThrowExceptionForHR(hr == 0 ? HResult.E_FAIL : hr);
        return (IInArchive)obj!;
    }

    internal static IOutArchive CreateOutArchive(ArchiveFormat format)
    {
        EnsureLoaded();
        Guid clsid = format.ClassId, iid = typeof(IOutArchive).GUID;
        int hr = _createObject!(ref clsid, ref iid, out object? obj);
        if (hr != 0 || obj == null) Marshal.ThrowExceptionForHR(hr == 0 ? HResult.E_FAIL : hr);
        return (IOutArchive)obj!;
    }

    /// <summary>ハンドラーに "x=9" "mt=on" のような設定を渡す (ISetProperties)。</summary>
    internal static void SetProperties(object handler, IReadOnlyList<KeyValuePair<string, object>> props)
    {
        if (props.Count == 0) return;
        if (handler is not ISetProperties sp) throw new NotSupportedException("この形式は設定を受け付けません。");
        int n = props.Count;
        IntPtr names = Marshal.AllocCoTaskMem(IntPtr.Size * n);
        IntPtr values = Marshal.AllocCoTaskMem(PropVariant.Size * n);
        new Span<byte>((void*)values, PropVariant.Size * n).Clear();
        var strs = new IntPtr[n];
        try
        {
            for (int i = 0; i < n; i++)
            {
                strs[i] = Marshal.StringToCoTaskMemUni(props[i].Key);
                Marshal.WriteIntPtr(names, i * IntPtr.Size, strs[i]);
                PropVariant.WriteValue(values + i * PropVariant.Size, props[i].Value);
            }
            int hr = sp.SetProperties(names, values, (uint)n);
            if (hr != 0) Marshal.ThrowExceptionForHR(hr);
        }
        finally
        {
            for (int i = 0; i < n; i++)
            {
                if (strs[i] != IntPtr.Zero) Marshal.FreeCoTaskMem(strs[i]);
                PropVariant.Clear(values + i * PropVariant.Size);
            }
            Marshal.FreeCoTaskMem(names);
            Marshal.FreeCoTaskMem(values);
        }
    }
}
