using System.IO.Hashing;
using System.Runtime.InteropServices;

namespace VeriArc.SevenZip;

/// <summary>.NET の Stream を 7-Zip の IInStream として渡すラッパー。</summary>
[ComVisible(true)]
internal sealed unsafe class InStreamWrapper : IInStream, ISequentialInStream, IStreamGetSize, IDisposable
{
    private readonly Stream _s;
    private readonly bool _own;
    private readonly Crc32? _crc;
    public Exception? Error { get; private set; }
    public long BytesRead { get; private set; }
    /// <summary>末尾まで読まれた (0 バイトの読み込みが返った)。</summary>
    public bool ReachedEnd { get; private set; }
    public bool Disposed { get; private set; }

    public InStreamWrapper(Stream s, bool own = true, bool computeCrc = false)
    {
        _s = s;
        _own = own;
        if (computeCrc) _crc = new Crc32();
    }

    /// <summary>
    /// 先頭から連続して読まれた範囲の CRC32。7-Zip は圧縮が効かないと巻き戻して読み直すことがあるため、
    /// 位置を追跡して「先頭から途切れずに末尾まで」読まれた場合だけ値を返す。
    /// </summary>
    public uint? Crc => _crc != null && _crcInvalid == false && _crcPos == SafeLength() ? _crc.GetCurrentHashAsUInt32() : null;
    private long _crcPos;
    private bool _crcInvalid;

    private long SafeLength()
    {
        try { return _s.Length; } catch { return -1; }
    }

    public int Read(IntPtr data, uint size, IntPtr processedSize)
    {
        try
        {
            long start = _crc != null ? _s.Position : 0;
            int total = 0;
            var span = new Span<byte>((void*)data, (int)size);
            // 7-Zip は要求サイズより少ない読み込みも受け付けるが、ストリーム末尾以外では満たした方が効率が良い
            while (total < span.Length)
            {
                int n = _s.Read(span[total..]);
                if (n <= 0) break;
                total += n;
            }
            if (_crc != null && total > 0)
            {
                if (start == _crcPos) { _crc.Append(span[..total]); _crcPos += total; }
                else if (start < _crcPos && start + total > _crcPos)
                {
                    int skip = (int)(_crcPos - start);
                    _crc.Append(span[skip..total]);
                    _crcPos = start + total;
                }
                else if (start > _crcPos) _crcInvalid = true;   // 飛ばして読まれた
            }
            BytesRead = Math.Max(BytesRead, _crc != null ? _crcPos : BytesRead + total);
            if (total == 0 && size > 0) ReachedEnd = true;
            if (processedSize != IntPtr.Zero) *(uint*)processedSize = (uint)total;
            return HResult.S_OK;
        }
        catch (Exception e)
        {
            Error = e;
            if (processedSize != IntPtr.Zero) *(uint*)processedSize = 0;
            return HResult.E_FAIL;
        }
    }

    public int Seek(long offset, uint seekOrigin, IntPtr newPosition)
    {
        try
        {
            long pos = _s.Seek(offset, (SeekOrigin)seekOrigin);
            if (newPosition != IntPtr.Zero) *(ulong*)newPosition = (ulong)pos;
            return HResult.S_OK;
        }
        catch (Exception e)
        {
            Error = e;
            return HResult.E_FAIL;
        }
    }

    public int GetSize(out ulong size)
    {
        try { size = (ulong)_s.Length; return HResult.S_OK; }
        catch { size = 0; return HResult.E_NOTIMPL; }
    }

    public void Dispose()
    {
        Disposed = true;
        if (_own) _s.Dispose();
    }
}

/// <summary>7-Zip が書き出すデータを .NET の Stream へ送るラッパー (CRC32 も計算する)。</summary>
[ComVisible(true)]
internal sealed unsafe class OutStreamWrapper : ISequentialOutStream, IOutStream, IDisposable
{
    private readonly Stream _s;
    private readonly bool _own;
    private readonly Crc32 _crc = new();
    private readonly Action<int>? _onWrite;
    public Exception? Error { get; private set; }
    public long Written { get; private set; }

    public OutStreamWrapper(Stream s, bool own = true, Action<int>? onWrite = null)
    {
        _s = s;
        _own = own;
        _onWrite = onWrite;
    }

    public uint Crc => _crc.GetCurrentHashAsUInt32();

    public int Write(IntPtr data, uint size, IntPtr processedSize)
    {
        try
        {
            var span = new ReadOnlySpan<byte>((void*)data, (int)size);
            _s.Write(span);
            _crc.Append(span);
            Written += size;
            _onWrite?.Invoke((int)size);
            if (processedSize != IntPtr.Zero) *(uint*)processedSize = size;
            return HResult.S_OK;
        }
        catch (Exception e)
        {
            Error = e;
            if (processedSize != IntPtr.Zero) *(uint*)processedSize = 0;
            return HResult.E_FAIL;
        }
    }

    public int Seek(long offset, uint seekOrigin, IntPtr newPosition)
    {
        try
        {
            long pos = _s.Seek(offset, (SeekOrigin)seekOrigin);
            if (newPosition != IntPtr.Zero) *(ulong*)newPosition = (ulong)pos;
            return HResult.S_OK;
        }
        catch (Exception e)
        {
            Error = e;
            return HResult.E_FAIL;
        }
    }

    public int SetSize(ulong newSize)
    {
        try { _s.SetLength((long)newSize); return HResult.S_OK; }
        catch (Exception e) { Error = e; return HResult.E_FAIL; }
    }

    public void Dispose()
    {
        if (_own) _s.Dispose();
    }
}

/// <summary>
/// 連番分割ファイル (name.7z.001, name.7z.002, ...) を 1 本のストリームとして読む。
/// </summary>
public sealed class ConcatReadStream : Stream
{
    private readonly FileStream[] _parts;
    private readonly long[] _starts;
    private readonly long _length;
    private long _pos;

    public ConcatReadStream(IEnumerable<string> paths)
    {
        _parts = paths.Select(p => new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16)).ToArray();
        _starts = new long[_parts.Length];
        long acc = 0;
        for (int i = 0; i < _parts.Length; i++) { _starts[i] = acc; acc += _parts[i].Length; }
        _length = acc;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;
    public override long Position { get => _pos; set => _pos = value; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int total = 0;
        while (buffer.Length > 0 && _pos < _length)
        {
            int idx = Array.BinarySearch(_starts, _pos);
            if (idx < 0) idx = ~idx - 1;
            while (idx + 1 < _parts.Length && _starts[idx + 1] <= _pos) idx++;   // 0 バイトのパートを飛ばす
            var part = _parts[idx];
            long local = _pos - _starts[idx];
            part.Position = local;
            int want = (int)Math.Min(buffer.Length, part.Length - local);
            int n = part.Read(buffer[..want]);
            if (n <= 0) break;
            total += n;
            _pos += n;
            buffer = buffer[n..];
        }
        return total;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        _pos = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _pos + offset,
            _ => _length + offset,
        };
        if (_pos < 0) throw new IOException("負の位置にはシークできません。");
        return _pos;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) foreach (var p in _parts) p.Dispose();
        base.Dispose(disposing);
    }
}
