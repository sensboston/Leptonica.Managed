using System;
using Leptonica;
using Xunit;

namespace Leptonica.Managed.Tests.PixTests;

/// <summary>Managed-only overloads that write into an existing Pix must match the allocating versions exactly.</summary>
public class PixReuseTests
{
    private static Pix Random(Random rng, int w, int h, int d, int density = 40)
    {
        Pix p = Pix.Create(w, h, d);
        uint max = d == 32 ? uint.MaxValue : (1u << d) - 1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) {
                if (d == 1) {
                    if (rng.Next(100) < density) p.SetPixel(x, y, 1);
                } else if (d == 24 || d == 32) {
                    p.SetPixel(x, y, (uint)rng.Next() & 0xffffff00u);
                } else {
                    p.SetPixel(x, y, (uint)rng.NextInt64(0, (long)max + 1));
                }
            }
        return p;
    }

    private static void AssertSame(Pix a, Pix b)
    {
        Assert.Equal(a.Width, b.Width);
        Assert.Equal(a.Height, b.Height);
        Assert.Equal(a.Depth, b.Depth);
        Assert.Equal(a.Wpl, b.Wpl);
        Assert.Equal(a.Spp, b.Spp);
        Assert.Equal(a.XRes, b.XRes);
        Assert.Equal(a.YRes, b.YRes);
        Assert.Equal(a.Text, b.Text);
        Assert.Equal(a.Colormap == null, b.Colormap == null);
        Assert.Equal(a.Data.Length, b.Data.Length);
        Assert.True(a.Data.AsSpan().SequenceEqual(b.Data), "raster differs");
    }

    [Fact]
    public void Reshape_ResetsToCreateState()
    {
        Pix p = Random(new Random(1), 37, 11, 8);
        p.XRes = 300; p.Text = "x";
        p.Reshape(37, 11, 8);   // same word count: array kept
        AssertSame(Pix.Create(37, 11, 8), p);
        p.Reshape(100, 3, 1);
        AssertSame(Pix.Create(100, 3, 1), p);
        p.Reshape(5, 5, 32);
        AssertSame(Pix.Create(5, 5, 32), p);
    }

    [Fact]
    public void Reshape_InvalidArguments()
    {
        Pix p = Pix.Create(4, 4, 8);
        Assert.ThrowsAny<ArgumentException>(() => p.Reshape(0, 4, 8));
        Assert.ThrowsAny<ArgumentException>(() => p.Reshape(4, 0, 8));
        Assert.ThrowsAny<ArgumentException>(() => p.Reshape(4, 4, 3));
        Assert.ThrowsAny<ArgumentException>(() => p.Reshape(1 << 28, 4, 32));
        AssertSame(Pix.Create(4, 4, 8), p);
    }

    [Theory]
    [InlineData(4, 8, L.L_BOUNDARY_BG)]
    [InlineData(8, 8, L.L_BOUNDARY_BG)]
    [InlineData(4, 8, L.L_BOUNDARY_FG)]
    [InlineData(8, 16, L.L_BOUNDARY_FG)]
    [InlineData(8, 16, L.L_BOUNDARY_BG)]
    public void DistanceFunction_IntoExisting_MatchesAllocating(int conn, int outdepth, int bc)
    {
        var rng = new Random(12345);
        Pix reuse = Pix.Create(3, 3, outdepth);
        int[] sizes = { 31, 64, 5, 130, 64, 33, 2, 77 };
        for (int i = 0; i < sizes.Length; i++) {
            Pix src = Random(rng, sizes[i], sizes[(i + 3) % sizes.Length], 1, 20 + 10 * i);
            Pix expected = src.DistanceFunction(conn, outdepth, bc);
            Pix got = src.DistanceFunction(conn, outdepth, bc, reuse);
            Assert.Same(reuse, got);
            AssertSame(expected, got);
        }
    }

    [Fact]
    public void DistanceFunction_IntoExisting_Errors()
    {
        Pix src = Pix.Create(10, 10, 1);
        Pix dst = Pix.Create(10, 10, 8);
        Assert.ThrowsAny<ArgumentException>(() => src.DistanceFunction(5, 8, L.L_BOUNDARY_BG, dst));
        Assert.ThrowsAny<ArgumentException>(() => src.DistanceFunction(4, 4, L.L_BOUNDARY_BG, dst));
        Assert.ThrowsAny<ArgumentException>(() => src.DistanceFunction(4, 8, 99, dst));
        Assert.ThrowsAny<ArgumentException>(() => src.DistanceFunction(4, 8, L.L_BOUNDARY_BG, src));
        Pix gray = Pix.Create(10, 10, 8);
        Assert.ThrowsAny<ArgumentException>(() => gray.DistanceFunction(4, 8, L.L_BOUNDARY_BG, dst));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public void ClipRectangle_IntoExisting_MatchesAllocating(int depth)
    {
        var rng = new Random(777 + depth);
        Pix src = Random(rng, 150, 90, depth);
        src.XRes = 300; src.YRes = 301; src.Text = "hello";
        Pix reuse = Pix.Create(2, 2, 1);
        for (int i = 0; i < 40; i++) {
            // some boxes stick out of the pix, some do not overlap at all
            int bx = rng.Next(-30, 170), by = rng.Next(-30, 110), bw = rng.Next(1, 80), bh = rng.Next(1, 60);
            if (bx < 0) bw += -bx;
            if (by < 0) bh += -by;
            Box box = Box.CreateValid(bx, by, bw, bh);
            Pix? expected = src.ClipRectangle(box, out Box? eb);
            Pix? got = src.ClipRectangle(box, reuse, out Box? gb);
            if (expected == null) {
                Assert.Null(got);
                Assert.Null(gb);
                continue;
            }
            Assert.Same(reuse, got);
            AssertSame(expected, got!);
            expected.GetDimensions(out _, out _, out _);
            eb!.GetGeometry(out int ex, out int ey, out int ew, out int eh);
            gb!.GetGeometry(out int gx, out int gy, out int gw, out int gh);
            Assert.Equal((ex, ey, ew, eh), (gx, gy, gw, gh));
        }
    }

    [Fact]
    public void ClipRectangle_IntoExisting_Colormap()
    {
        var rng = new Random(5);
        Pix src = Random(rng, 40, 30, 4, 0);
        PixColormap cmap = PixColormap.Create(4);
        for (int i = 0; i < 16; i++) cmap.AddColor(i * 16, 255 - i * 16, i);
        src.SetColormap(cmap);
        Pix reuse = Pix.Create(7, 7, 4);
        Pix expected = src.ClipRectangle(Box.Create(3, 4, 20, 10), out _)!;
        Pix got = src.ClipRectangle(Box.Create(3, 4, 20, 10), reuse, out _)!;
        AssertSame(expected, got);
        Assert.NotNull(got.Colormap);
        Assert.Equal(16, got.Colormap!.Count);
        // reuse with a source without colormap drops it
        Pix plain = Random(rng, 40, 30, 4);
        Pix got2 = plain.ClipRectangle(Box.Create(0, 0, 10, 10), reuse, out _)!;
        Assert.Null(got2.Colormap);
    }

    [Fact]
    public void ClipRectangle_IntoExisting_NoOverlapLeavesDestinationAlone()
    {
        Pix src = Pix.Create(20, 20, 8);
        Pix dst = Random(new Random(3), 6, 6, 8);
        uint[] before = (uint[])dst.Data.Clone();
        Assert.Null(src.ClipRectangle(Box.Create(100, 100, 5, 5), dst, out Box? bc));
        Assert.Null(bc);
        Assert.Equal(before, dst.Data);
    }

    [Fact]
    public void ClipRectangle_IntoExisting_Errors()
    {
        Pix src = Pix.Create(20, 20, 8);
        Assert.ThrowsAny<ArgumentException>(() => src.ClipRectangle(Box.Create(0, 0, 5, 5), src, out _));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(4, false)]
    [InlineData(8, false)]
    [InlineData(8, true)]
    [InlineData(16, false)]
    [InlineData(32, false)]
    [InlineData(32, true)]
    public void ConvertTo8_IntoExisting_MatchesAllocating(int depth, bool cmap)
    {
        var rng = new Random(99 + depth);
        Pix reuse = Pix.Create(4, 4, 32);
        int[] sizes = { 33, 8, 70, 33, 19 };
        for (int i = 0; i < sizes.Length; i++) {
            Pix src = Random(rng, sizes[i], sizes[(i + 1) % sizes.Length], depth);
            src.XRes = 150; src.Text = "t" + i;
            Pix expected = src.ConvertTo8(cmap);
            Pix got = src.ConvertTo8(cmap, reuse);
            Assert.Same(reuse, got);
            Assert.Equal(expected.Colormap != null, got.Colormap != null);
            Assert.Equal(expected.Width, got.Width);
            Assert.Equal(expected.Height, got.Height);
            Assert.Equal(8, got.Depth);
            Assert.True(expected.Data.AsSpan().SequenceEqual(got.Data));
            Assert.Equal(expected.XRes, got.XRes);
            Assert.Equal(expected.Text, got.Text);
        }
    }

    [Fact]
    public void ConvertTo8_IntoExisting_Errors()
    {
        Pix src = Pix.Create(10, 10, 8);
        Assert.ThrowsAny<ArgumentException>(() => src.ConvertTo8(false, src));
    }
}
