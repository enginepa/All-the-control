using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using ATC.Sdk.Adapters;
using ATC.Sdk.Models;

namespace ATC.Sdk.Ipc;

/// <summary>
/// Cross-architecture (x64 &lt;-&gt; x86) zero-copy Seqlock MemoryMappedFile frame buffer.
/// Fixed 40-byte little-endian header:
///   [0..4]   Magic ("HWFB" = 0x42465748)
///   [4..8]   Version (1)
///   [8..16]  Seq (Int64; odd = writing, even = committed)
///   [16..24] TimestampUs (Int64)
///   [24..28] Width (Int32)
///   [28..32] Height (Int32)
///   [32..36] ColorFormat (Int32)
///   [36..40] PayloadLength (Int32)
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SeqlockFrameBuffer : IDisposable
{
    public const int HeaderSize = 40;
    public const uint Magic = 0x42465748; // "HWFB" little-endian
    public const int FormatVersion = 1;
    private const int SeqOffset = 8;

    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _accessor;
    private long _writeSeq;
    private int _disposed;

    public string Name { get; }
    public int Capacity { get; }
    public bool IsOwner { get; }

    private SeqlockFrameBuffer(MemoryMappedFile mmf, MemoryMappedViewAccessor accessor, string name, int capacity, bool isOwner)
    {
        _mmf = mmf;
        _accessor = accessor;
        Name = name;
        Capacity = capacity;
        IsOwner = isOwner;
    }

    public static SeqlockFrameBuffer Create(string name, int payloadCapacity)
    {
        if (payloadCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(payloadCapacity));
        }

        var totalBytes = HeaderSize + payloadCapacity;
        var mmf = MemoryMappedFile.CreateOrOpen(name, totalBytes, MemoryMappedFileAccess.ReadWrite);
        var accessor = mmf.CreateViewAccessor(0, totalBytes, MemoryMappedFileAccess.ReadWrite);

        accessor.Write(0, Magic);
        accessor.Write(4, FormatVersion);
        accessor.Write(8, 0L);
        accessor.Write(16, 0L);
        accessor.Write(24, 0);
        accessor.Write(28, 0);
        accessor.Write(32, 0);
        accessor.Write(36, 0);
        accessor.Flush();

        return new SeqlockFrameBuffer(mmf, accessor, name, payloadCapacity, isOwner: true);
    }

    public static SeqlockFrameBuffer Attach(string name, int payloadCapacity)
    {
        var totalBytes = HeaderSize + payloadCapacity;
        var mmf = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
        var accessor = mmf.CreateViewAccessor(0, totalBytes, MemoryMappedFileAccess.ReadWrite);
        return new SeqlockFrameBuffer(mmf, accessor, name, payloadCapacity, isOwner: false);
    }

    public long WriteFrame(ReadOnlySpan<byte> payload, int width, int height, ColorFormat colorFormat)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(SeqlockFrameBuffer));
        }
        if (payload.Length > Capacity)
        {
            throw new ArgumentException($"Frame length {payload.Length} exceeds SHM capacity {Capacity}.");
        }

        var oddSeq = _writeSeq + 1;
        var evenSeq = _writeSeq + 2;
        var tsUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;

        // Enter seqlock write window (odd seq)
        _accessor.Write(0, Magic);
        _accessor.Write(4, FormatVersion);
        _accessor.Write(SeqOffset, oddSeq);
        Thread.MemoryBarrier();

        _accessor.Write(16, tsUs);
        _accessor.Write(24, width);
        _accessor.Write(28, height);
        _accessor.Write(32, (int)colorFormat);
        _accessor.Write(36, payload.Length);

        if (payload.Length > 0)
        {
            var rented = payload.ToArray();
            _accessor.WriteArray(HeaderSize, rented, 0, rented.Length);
        }

        Thread.MemoryBarrier();
        _accessor.Write(SeqOffset, evenSeq);
        _writeSeq = evenSeq;
        return evenSeq;
    }

    public bool TryReadUpdatedFrame(long lastSeq, ref byte[] scratchBuffer, out FrameHeader? header, out int payloadLength)
    {
        header = null;
        payloadLength = 0;

        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        var magic = _accessor.ReadUInt32(0);
        var version = _accessor.ReadInt32(4);
        if (magic != Magic || version != FormatVersion)
        {
            return false;
        }

        var seq1 = _accessor.ReadInt64(SeqOffset);
        Thread.MemoryBarrier();
        if (seq1 <= 0 || seq1 == lastSeq || (seq1 & 1L) == 1L)
        {
            return false;
        }

        var tsUs = _accessor.ReadInt64(16);
        var width = _accessor.ReadInt32(24);
        var height = _accessor.ReadInt32(28);
        var colorFmt = _accessor.ReadInt32(32);
        var len = _accessor.ReadInt32(36);
        if (len < 0 || len > Capacity)
        {
            return false;
        }

        if (scratchBuffer.Length < len)
        {
            scratchBuffer = new byte[len];
        }
        if (len > 0)
        {
            _accessor.ReadArray(HeaderSize, scratchBuffer, 0, len);
        }

        Thread.MemoryBarrier();
        var seq2 = _accessor.ReadInt64(SeqOffset);
        if (seq2 != seq1)
        {
            return false;
        }

        header = new FrameHeader
        {
            Sequence = seq1,
            TimestampUs = tsUs,
            Width = width,
            Height = height,
            ColorFormat = (ColorFormat)colorFmt,
            PayloadLength = len,
        };
        payloadLength = len;
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        _accessor.Dispose();
        _mmf.Dispose();
    }
}
