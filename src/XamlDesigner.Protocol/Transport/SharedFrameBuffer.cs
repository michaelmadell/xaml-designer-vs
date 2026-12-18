using System.Buffers;
using System.IO.MemoryMappedFiles;

namespace XamlDesigner.Protocol.Transport;

/// <summary>
/// Fixed 32-byte header stored at the start of a shared-memory BGRA32 frame buffer.
/// </summary>
public readonly record struct FrameHeader(
    long Sequence,
    int Width,
    int Height,
    int Stride,
    double DpiScale);

/// <summary>
/// Single-writer, reader-safe shared-memory BGRA32 pixel frame buffer backed by <see cref="MemoryMappedFile"/>.
/// </summary>
public sealed class SharedFrameBuffer : IDisposable
{
    /// <summary>
    /// 32-byte header layout:
    /// [0..8)   Int64 Sequence (0 = empty, &lt;0 = write in progress, &gt;0 = committed frame)
    /// [8..12)  Int32 Width
    /// [12..16) Int32 Height
    /// [16..20) Int32 Stride
    /// [20..24) Int32 Reserved (0)
    /// [24..32) Double DpiScale
    /// </summary>
    public const int HeaderSizeBytes = 32;

    private const int SequenceOffset = 0;
    private const int WidthOffset = 8;
    private const int HeightOffset = 12;
    private const int StrideOffset = 16;
    private const int ReservedOffset = 20;
    private const int DpiScaleOffset = 24;

    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _accessor;
    private readonly bool _isWriter;
    private readonly long _totalCapacityBytes;
    private bool _disposed;

    private SharedFrameBuffer(MemoryMappedFile mmf, MemoryMappedViewAccessor accessor, bool isWriter, long totalCapacityBytes)
    {
        _mmf = mmf;
        _accessor = accessor;
        _isWriter = isWriter;
        _totalCapacityBytes = totalCapacityBytes;
    }

    public static SharedFrameBuffer CreateWriter(string name, int initialCapacityBytes)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Shared frame buffer name must not be empty.", nameof(name));
        }

        if (initialCapacityBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initialCapacityBytes), initialCapacityBytes, "Initial capacity must be positive.");
        }

        long totalCapacity = checked((long)HeaderSizeBytes + initialCapacityBytes);
        var mmf = MemoryMappedFile.CreateOrOpen(name, totalCapacity, MemoryMappedFileAccess.ReadWrite);
        try
        {
            var accessor = mmf.CreateViewAccessor(0, totalCapacity, MemoryMappedFileAccess.ReadWrite);
            return new SharedFrameBuffer(mmf, accessor, isWriter: true, totalCapacity);
        }
        catch
        {
            mmf.Dispose();
            throw;
        }
    }

    public static SharedFrameBuffer OpenReader(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Shared frame buffer name must not be empty.", nameof(name));
        }

        var mmf = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
        try
        {
            var accessor = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (accessor.Capacity < HeaderSizeBytes)
            {
                accessor.Dispose();
                throw new InvalidDataException($"Shared frame buffer '{name}' is smaller than the {HeaderSizeBytes}-byte header.");
            }

            return new SharedFrameBuffer(mmf, accessor, isWriter: false, accessor.Capacity);
        }
        catch
        {
            mmf.Dispose();
            throw;
        }
    }

    public void WriteFrame(long sequence, int width, int height, double dpiScale, ReadOnlySpan<byte> bgraPixels)
    {
        ThrowIfDisposed();
        if (!_isWriter)
        {
            throw new InvalidOperationException("Cannot write frames to a read-only SharedFrameBuffer.");
        }

        if (sequence <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence), sequence, "Frame sequence must be positive.");
        }

        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "Frame width must be positive.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "Frame height must be positive.");
        }

        if (double.IsNaN(dpiScale) || double.IsInfinity(dpiScale) || dpiScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dpiScale), dpiScale, "DPI scale must be a finite positive number.");
        }

        int stride = checked(width * 4);
        int requiredBytes = checked(stride * height);

        if (bgraPixels.Length < requiredBytes)
        {
            throw new ArgumentException(
                $"Pixel buffer length ({bgraPixels.Length}) is smaller than required BGRA32 size ({requiredBytes}).",
                nameof(bgraPixels));
        }

        long availablePixelBytes = _totalCapacityBytes - HeaderSizeBytes;
        if (requiredBytes > availablePixelBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(bgraPixels),
                requiredBytes,
                $"Frame size ({requiredBytes} bytes) exceeds buffer capacity ({availablePixelBytes} bytes).");
        }

        // Mark write in progress so concurrent readers detect torn reads cleanly.
        _accessor.Write(SequenceOffset, -sequence);
        Thread.MemoryBarrier();

        byte[] rented = ArrayPool<byte>.Shared.Rent(requiredBytes);
        try
        {
            bgraPixels.Slice(0, requiredBytes).CopyTo(rented);
            _accessor.WriteArray(HeaderSizeBytes, rented, 0, requiredBytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }

        _accessor.Write(WidthOffset, width);
        _accessor.Write(HeightOffset, height);
        _accessor.Write(StrideOffset, stride);
        _accessor.Write(ReservedOffset, 0);
        _accessor.Write(DpiScaleOffset, dpiScale);

        Thread.MemoryBarrier();
        _accessor.Write(SequenceOffset, sequence);
    }

    public bool TryReadFrame(out FrameHeader header, out byte[] pixels)
    {
        ThrowIfDisposed();

        const int maxAttempts = 3;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            long seqBefore = _accessor.ReadInt64(SequenceOffset);
            if (seqBefore <= 0)
            {
                break;
            }

            Thread.MemoryBarrier();

            int width = _accessor.ReadInt32(WidthOffset);
            int height = _accessor.ReadInt32(HeightOffset);
            int stride = _accessor.ReadInt32(StrideOffset);
            double dpiScale = _accessor.ReadDouble(DpiScaleOffset);

            if (width <= 0 || height <= 0 || stride < width * 4 || double.IsNaN(dpiScale) || double.IsInfinity(dpiScale) || dpiScale <= 0)
            {
                if (_accessor.ReadInt64(SequenceOffset) != seqBefore)
                {
                    continue;
                }

                break;
            }

            long requiredLong = (long)stride * height;
            long availablePixelBytes = _totalCapacityBytes - HeaderSizeBytes;
            if (requiredLong <= 0 || requiredLong > int.MaxValue || requiredLong > availablePixelBytes)
            {
                if (_accessor.ReadInt64(SequenceOffset) != seqBefore)
                {
                    continue;
                }

                break;
            }

            int requiredBytes = (int)requiredLong;
            var buffer = new byte[requiredBytes];
            _accessor.ReadArray(HeaderSizeBytes, buffer, 0, requiredBytes);

            Thread.MemoryBarrier();
            long seqAfter = _accessor.ReadInt64(SequenceOffset);
            if (seqBefore == seqAfter)
            {
                header = new FrameHeader(seqAfter, width, height, stride, dpiScale);
                pixels = buffer;
                return true;
            }
        }

        header = default;
        pixels = Array.Empty<byte>();
        return false;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(SharedFrameBuffer));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _accessor.Dispose();
        _mmf.Dispose();
    }
}
