using System.Runtime.InteropServices;

namespace VeriArc.SevenZip;

// 7-Zip (7z.dll) の COM 風インターフェース定義。
// GUID は {23170F69-40C1-278A-0000-00yy00xx0000} (yy = グループ, xx = インターフェース番号)。
// .NET の ComImport は継承した vtable を自動で並べないため、派生インターフェースでは基底のメソッドを先頭に再宣言している。
// ポインタ引数 (PROPVARIANT* / UInt64* / UInt32*) は null が来ることがあるので IntPtr で受ける。

internal static class HResult
{
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int E_NOTIMPL = unchecked((int)0x80004001);
    public const int E_ABORT = unchecked((int)0x80004004);
    public const int E_FAIL = unchecked((int)0x80004005);
    public const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
    public const int E_INVALIDARG = unchecked((int)0x80070057);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000000050000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IProgress
{
    [PreserveSig] int SetTotal(ulong total);
    [PreserveSig] int SetCompleted(IntPtr completeValue);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000300010000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISequentialInStream
{
    [PreserveSig] int Read(IntPtr data, uint size, IntPtr processedSize);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000300020000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISequentialOutStream
{
    [PreserveSig] int Write(IntPtr data, uint size, IntPtr processedSize);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000300030000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IInStream
{
    [PreserveSig] int Read(IntPtr data, uint size, IntPtr processedSize);
    [PreserveSig] int Seek(long offset, uint seekOrigin, IntPtr newPosition);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000300040000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOutStream
{
    [PreserveSig] int Write(IntPtr data, uint size, IntPtr processedSize);
    [PreserveSig] int Seek(long offset, uint seekOrigin, IntPtr newPosition);
    [PreserveSig] int SetSize(ulong newSize);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000300060000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IStreamGetSize
{
    [PreserveSig] int GetSize(out ulong size);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000500100000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICryptoGetTextPassword
{
    [PreserveSig] int CryptoGetTextPassword([MarshalAs(UnmanagedType.BStr)] out string? password);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000500110000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICryptoGetTextPassword2
{
    [PreserveSig] int CryptoGetTextPassword2(out int passwordIsDefined, [MarshalAs(UnmanagedType.BStr)] out string? password);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600030000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISetProperties
{
    [PreserveSig] int SetProperties(IntPtr names, IntPtr values, uint numProps);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600100000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IArchiveOpenCallback
{
    [PreserveSig] int SetTotal(IntPtr files, IntPtr bytes);
    [PreserveSig] int SetCompleted(IntPtr files, IntPtr bytes);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600200000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IArchiveExtractCallback
{
    [PreserveSig] int SetTotal(ulong total);
    [PreserveSig] int SetCompleted(IntPtr completeValue);
    [PreserveSig] int GetStream(uint index, [MarshalAs(UnmanagedType.Interface)] out ISequentialOutStream? outStream, int askExtractMode);
    [PreserveSig] int PrepareOperation(int askExtractMode);
    [PreserveSig] int SetOperationResult(int opRes);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600300000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IArchiveOpenVolumeCallback
{
    [PreserveSig] int GetProperty(uint propID, IntPtr value);
    [PreserveSig] int GetStream([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Interface)] out IInStream? inStream);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600600000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IInArchive
{
    [PreserveSig] int Open(IInStream stream, IntPtr maxCheckStartPosition, [MarshalAs(UnmanagedType.Interface)] IArchiveOpenCallback? openCallback);
    [PreserveSig] int Close();
    [PreserveSig] int GetNumberOfItems(out uint numItems);
    [PreserveSig] int GetProperty(uint index, uint propID, IntPtr value);
    [PreserveSig] int Extract(IntPtr indices, uint numItems, int testMode, [MarshalAs(UnmanagedType.Interface)] IArchiveExtractCallback extractCallback);
    [PreserveSig] int GetArchiveProperty(uint propID, IntPtr value);
    [PreserveSig] int GetNumberOfProperties(out uint numProps);
    [PreserveSig] int GetPropertyInfo(uint index, IntPtr name, IntPtr propID, IntPtr varType);
    [PreserveSig] int GetNumberOfArchiveProperties(out uint numProps);
    [PreserveSig] int GetArchivePropertyInfo(uint index, IntPtr name, IntPtr propID, IntPtr varType);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600800000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IArchiveUpdateCallback
{
    [PreserveSig] int SetTotal(ulong total);
    [PreserveSig] int SetCompleted(IntPtr completeValue);
    [PreserveSig] int GetUpdateItemInfo(uint index, IntPtr newData, IntPtr newProps, IntPtr indexInArchive);
    [PreserveSig] int GetProperty(uint index, uint propID, IntPtr value);
    [PreserveSig] int GetStream(uint index, [MarshalAs(UnmanagedType.Interface)] out ISequentialInStream? inStream);
    [PreserveSig] int SetOperationResult(int operationResult);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600820000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IArchiveUpdateCallback2
{
    [PreserveSig] int SetTotal(ulong total);
    [PreserveSig] int SetCompleted(IntPtr completeValue);
    [PreserveSig] int GetUpdateItemInfo(uint index, IntPtr newData, IntPtr newProps, IntPtr indexInArchive);
    [PreserveSig] int GetProperty(uint index, uint propID, IntPtr value);
    [PreserveSig] int GetStream(uint index, [MarshalAs(UnmanagedType.Interface)] out ISequentialInStream? inStream);
    [PreserveSig] int SetOperationResult(int operationResult);
    [PreserveSig] int GetVolumeSize(uint index, IntPtr size);
    [PreserveSig] int GetVolumeStream(uint index, [MarshalAs(UnmanagedType.Interface)] out ISequentialOutStream? volumeStream);
}

[ComImport, Guid("23170F69-40C1-278A-0000-000600A00000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOutArchive
{
    [PreserveSig] int UpdateItems([MarshalAs(UnmanagedType.Interface)] ISequentialOutStream outStream, uint numItems, [MarshalAs(UnmanagedType.Interface)] IArchiveUpdateCallback updateCallback);
    [PreserveSig] int GetFileTimeType(out uint type);
}

/// <summary>7-Zip のプロパティ ID (PropID.h)。</summary>
internal static class PropId
{
    public const uint Path = 3, Name = 4, Extension = 5, IsDir = 6, Size = 7, PackSize = 8, Attrib = 9,
        CTime = 10, ATime = 11, MTime = 12, Solid = 13, Commented = 14, Encrypted = 15, SplitBefore = 16, SplitAfter = 17,
        Crc = 19, Type = 20, IsAnti = 21, Method = 22, HostOS = 23, Comment = 28, Position = 29,
        IsVolume = 35, Offset = 36, NumVolumes = 39, PhySize = 44, HeadersSize = 45, SymLink = 54, Error = 55,
        NtSecure = 62, IsAltStream = 63, IsAux = 64, IsDeleted = 65, ErrorType = 69, NumErrors = 70, ErrorFlags = 71,
        WarningFlags = 72, Warning = 73, UnpackSize = 78, TotalPhySize = 79, VolumeIndex = 80, CodePage = 83,
        IsNotArcType = 84, TailSize = 87, EmbeddedStubSize = 88, NtReparse = 89, HardLink = 90;
}

/// <summary>GetHandlerProperty2 のプロパティ ID。</summary>
internal static class HandlerPropId
{
    public const uint Name = 0, ClassId = 1, Extension = 2, AddExtension = 3, Update = 4, KeepName = 5,
        Signature = 6, MultiSignature = 7, SignatureOffset = 8, AltStreams = 9, NtSecure = 10, Flags = 11;
}

/// <summary>IArchiveExtractCallback::SetOperationResult の結果コード。</summary>
public enum OperationResult
{
    OK = 0,
    UnsupportedMethod = 1,
    DataError = 2,
    CrcError = 3,
    Unavailable = 4,
    UnexpectedEnd = 5,
    DataAfterEnd = 6,
    IsNotArc = 7,
    HeadersError = 8,
    WrongPassword = 9,
}

[Flags]
public enum ArchiveErrorFlags : uint
{
    None = 0,
    IsNotArc = 1,
    HeadersError = 2,
    EncryptedHeadersError = 4,
    UnavailableStart = 8,
    UnconfirmedStart = 16,
    UnexpectedEnd = 32,
    DataAfterEnd = 64,
    UnsupportedMethod = 128,
    UnsupportedFeature = 256,
    DataError = 512,
    CrcError = 1024,
}

internal static class AskMode
{
    public const int Extract = 0, Test = 1, Skip = 2;
}

/// <summary>
/// PROPVARIANT の読み書き。x64 では 24 バイト (vt 2 + 予約 6 + 値 16)。値は先頭 8 バイトのみ使う。
/// </summary>
internal static unsafe class PropVariant
{
    public const ushort VT_EMPTY = 0, VT_I2 = 2, VT_I4 = 3, VT_BSTR = 8, VT_BOOL = 11, VT_I1 = 16, VT_UI1 = 17,
        VT_UI2 = 18, VT_UI4 = 19, VT_I8 = 20, VT_UI8 = 21, VT_INT = 22, VT_UINT = 23, VT_FILETIME = 64;

    public static readonly int Size = 8 + 2 * IntPtr.Size;

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(IntPtr pvar);

    public static IntPtr Alloc()
    {
        IntPtr p = Marshal.AllocCoTaskMem(Size);
        new Span<byte>((void*)p, Size).Clear();
        return p;
    }

    public static void Free(IntPtr p)
    {
        if (p == IntPtr.Zero) return;
        PropVariantClear(p);
        Marshal.FreeCoTaskMem(p);
    }

    public static void Clear(IntPtr p) => PropVariantClear(p);

    public static ushort Vt(IntPtr p) => *(ushort*)p;

    public static object? Read(IntPtr p)
    {
        ushort vt = *(ushort*)p;
        byte* v = (byte*)p + 8;
        switch (vt)
        {
            case VT_EMPTY: return null;
            case VT_BSTR:
                IntPtr b = *(IntPtr*)v;
                return b == IntPtr.Zero ? "" : Marshal.PtrToStringBSTR(b);
            case VT_BOOL: return *(short*)v != 0;
            case VT_I1: return (long)*(sbyte*)v;
            case VT_UI1: return (ulong)*v;
            case VT_I2: return (long)*(short*)v;
            case VT_UI2: return (ulong)*(ushort*)v;
            case VT_I4: case VT_INT: return (long)*(int*)v;
            case VT_UI4: case VT_UINT: return (ulong)*(uint*)v;
            case VT_I8: return *(long*)v;
            case VT_UI8: return *(ulong*)v;
            case VT_FILETIME:
                long ft = *(long*)v;
                return ft <= 0 ? null : DateTime.FromFileTimeUtc(ft);
            default: return null;
        }
    }

    /// <summary>BSTR に入った生バイト列 (GetHandlerProperty2 の ClassID / Signature) を読む。</summary>
    public static byte[]? ReadBstrBytes(IntPtr p)
    {
        if (*(ushort*)p != VT_BSTR) return null;
        IntPtr b = *(IntPtr*)((byte*)p + 8);
        if (b == IntPtr.Zero) return [];
        int len = *(int*)((byte*)b - 4);
        var arr = new byte[len];
        Marshal.Copy(b, arr, 0, len);
        return arr;
    }

    public static void WriteEmpty(IntPtr p) { *(ushort*)p = VT_EMPTY; }

    public static void WriteBool(IntPtr p, bool value)
    {
        *(ushort*)p = VT_BOOL;
        *(short*)((byte*)p + 8) = (short)(value ? -1 : 0);
    }

    public static void WriteUInt32(IntPtr p, uint value)
    {
        *(ushort*)p = VT_UI4;
        *(uint*)((byte*)p + 8) = value;
    }

    public static void WriteUInt64(IntPtr p, ulong value)
    {
        *(ushort*)p = VT_UI8;
        *(ulong*)((byte*)p + 8) = value;
    }

    public static void WriteFileTime(IntPtr p, DateTime utc)
    {
        *(ushort*)p = VT_FILETIME;
        *(long*)((byte*)p + 8) = utc.ToFileTimeUtc();
    }

    /// <summary>BSTR を確保して書き込む。解放は受け取った側 (7-Zip) が PropVariantClear で行う。</summary>
    public static void WriteString(IntPtr p, string value)
    {
        *(ushort*)p = VT_BSTR;
        *(IntPtr*)((byte*)p + 8) = Marshal.StringToBSTR(value);
    }

    public static void WriteValue(IntPtr p, object? value)
    {
        switch (value)
        {
            case null: WriteEmpty(p); break;
            case bool b: WriteBool(p, b); break;
            case uint u: WriteUInt32(p, u); break;
            case int i: WriteUInt32(p, (uint)i); break;
            case ulong ul: WriteUInt64(p, ul); break;
            case long l: WriteUInt64(p, (ulong)l); break;
            case DateTime d: WriteFileTime(p, d.ToUniversalTime()); break;
            case string s: WriteString(p, s); break;
            default: throw new ArgumentException($"PROPVARIANT に変換できない型: {value.GetType()}");
        }
    }
}
