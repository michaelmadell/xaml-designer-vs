using XamlDesigner.Protocol.Transport;
using Xunit;

namespace XamlDesigner.Protocol.Tests;

public sealed class SharedFrameBufferTests
{
    [Fact]
    public void SharedFrameBuffer_WritesAndReadsFrameAndHandlesViewportGrowth()
    {
        // Review Focus #4
        var name = $"xd_test_{Guid.NewGuid():N}";
        using var writer = SharedFrameBuffer.CreateWriter(name, initialCapacityBytes: 1024);
        var smallPixels = new byte[4 * 4 * 4]; // 4x4 BGRA
        smallPixels[0] = 0xAA;
        writer.WriteFrame(1, 4, 4, 1.0, smallPixels);

        using var reader = SharedFrameBuffer.OpenReader(name);
        Assert.True(reader.TryReadFrame(out var h1, out var p1));
        Assert.Equal(1, h1.Sequence);
        Assert.Equal(4, h1.Width);
        Assert.Equal(4, h1.Height);
        Assert.Equal(16, h1.Stride);
        Assert.Equal(1.0, h1.DpiScale);
        Assert.Equal(0xAA, p1[0]);

        // Grow beyond initial 1024-byte capacity using versioned buffer name
        var grownName = $"{name}_v2";
        using var writer2 = SharedFrameBuffer.CreateWriter(grownName, initialCapacityBytes: 64 * 64 * 4);
        var largePixels = new byte[64 * 64 * 4];
        largePixels[^1] = 0x55;
        writer2.WriteFrame(2, 64, 64, 1.5, largePixels);

        using var reader2 = SharedFrameBuffer.OpenReader(grownName);
        Assert.True(reader2.TryReadFrame(out var h2, out var p2));
        Assert.Equal(2, h2.Sequence);
        Assert.Equal(64, h2.Width);
        Assert.Equal(64, h2.Height);
        Assert.Equal(256, h2.Stride);
        Assert.Equal(1.5, h2.DpiScale);
        Assert.Equal(0x55, p2[^1]);
    }

    [Fact]
    public void TryReadFrame_ReturnsFalseBeforeFirstWrite()
    {
        var name = $"xd_empty_{Guid.NewGuid():N}";
        using var writer = SharedFrameBuffer.CreateWriter(name, initialCapacityBytes: 256);
        using var reader = SharedFrameBuffer.OpenReader(name);

        Assert.False(reader.TryReadFrame(out var header, out var pixels));
        Assert.Equal(0, header.Sequence);
        Assert.Empty(pixels);
    }

    [Fact]
    public void WriteFrame_RejectsInvalidDimensionsOrInsufficientCapacity()
    {
        var name = $"xd_invalid_{Guid.NewGuid():N}";
        using var writer = SharedFrameBuffer.CreateWriter(name, initialCapacityBytes: 64);

        Assert.Throws<ArgumentOutOfRangeException>(() => writer.WriteFrame(1, 0, 4, 1.0, Array.Empty<byte>()));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.WriteFrame(1, 4, 0, 1.0, Array.Empty<byte>()));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.WriteFrame(1, 4, 4, 0.0, new byte[64]));
        Assert.Throws<ArgumentException>(() => writer.WriteFrame(1, 4, 4, 1.0, new byte[16]));
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.WriteFrame(1, 8, 8, 1.0, new byte[8 * 8 * 4]));
    }
}
