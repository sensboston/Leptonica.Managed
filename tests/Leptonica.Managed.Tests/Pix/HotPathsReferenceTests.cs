using System;
using Leptonica;
using Xunit;

namespace Leptonica.Managed.Tests;

/// <summary>
/// Randomized (fixed seed) comparisons of the word-level scans and counts against simple
/// pixel-by-pixel reference implementations that follow the original C loops.
/// </summary>
public class HotPathsReferenceTests
{
    private static int Bit(Pix pix, int x, int y)
    {
        pix.GetPixel(x, y, out uint v);
        return (int)v;
    }

    private static Pix RandomPix(Random rng, int w, int h, int mode)
    {
        Pix pix = Pix.Create(w, h, 1);
        switch (mode) {
        case 0:  // empty
            break;
        case 1:  // a few isolated pixels
            for (int k = 0; k < 1 + rng.Next(4); k++)
                pix.SetPixel(rng.Next(w), rng.Next(h), 1);
            break;
        case 2:  // dense noise
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (rng.Next(3) == 0)
                        pix.SetPixel(x, y, 1);
            break;
        default:  // sparse noise
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (rng.Next(200) == 0)
                        pix.SetPixel(x, y, 1);
            break;
        }
        return pix;
    }

    private static Box? RandomBox(Random rng, int w, int h)
    {
        switch (rng.Next(6)) {
        case 0:
            return null;
        case 1:  // whole image
            return Box.Create(0, 0, w, h);
        case 2:  // sticking out of the image
            return Box.Create(-rng.Next(5), -rng.Next(5), w + 5, h + 5);
        default:
            int x = rng.Next(w), y = rng.Next(h);
            int bw = 1 + rng.Next(w - x), bh = 1 + rng.Next(h - y);
            return Box.Create(x, y, bw, bh);
        }
    }

    // Reference for pixScanForForeground: the original pixel-by-pixel loops.
    private static bool RefScan(Pix pix, Box? box, int flag, out int loc)
    {
        loc = 0;
        int w = pix.Width, h = pix.Height;
        int bx = 0, by = 0, bw = w, bh = h;
        if (box != null) {
            Box? c = box.ClipToRectangleOrNull(w, h);
            Assert.NotNull(c);
            c!.GetGeometry(out bx, out by, out bw, out bh);
        }
        int x0 = bx, y0 = by, x1 = bx + bw - 1, y1 = by + bh - 1;
        if (flag == L.L_FROM_LEFT) {
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                    if (Bit(pix, x, y) != 0) { loc = x; return true; }
        } else if (flag == L.L_FROM_RIGHT) {
            for (int x = x1; x >= x0; x--)
                for (int y = y0; y <= y1; y++)
                    if (Bit(pix, x, y) != 0) { loc = x; return true; }
        } else if (flag == L.L_FROM_TOP) {
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    if (Bit(pix, x, y) != 0) { loc = y; return true; }
        } else {
            for (int y = y1; y >= y0; y--)
                for (int x = x0; x <= x1; x++)
                    if (Bit(pix, x, y) != 0) { loc = y; return true; }
        }
        return false;
    }

    private static readonly int[] Flags =
        { L.L_FROM_LEFT, L.L_FROM_RIGHT, L.L_FROM_TOP, L.L_FROM_BOT };

    // Widths around word boundaries, including a single word and exact multiples.
    private static readonly int[] Widths = { 1, 2, 31, 32, 33, 63, 64, 65, 95, 96, 97, 130 };

    [Fact]
    public void ScanForForeground_MatchesReference()
    {
        var rng = new Random(20261207);
        int checks = 0;
        foreach (int w in Widths) {
            for (int iter = 0; iter < 60; iter++) {
                int h = 1 + rng.Next(40);
                Pix pix = RandomPix(rng, w, h, iter % 4);
                for (int k = 0; k < 6; k++) {
                    Box? box = RandomBox(rng, w, h);
                    foreach (int flag in Flags) {
                        bool exp = RefScan(pix, box, flag, out int expLoc);
                        bool got = pix.ScanForForeground(box, flag, out int gotLoc);
                        Assert.Equal(exp, got);
                        Assert.Equal(expLoc, gotLoc);
                        checks++;
                    }
                }
            }
        }
        Assert.True(checks > 10000);
    }

    [Fact]
    public void ScanForForeground_BitsOnlyOutsideTheBox()
    {
        // Set bits sit in the words the box touches, but outside the box columns.
        Pix pix = Pix.Create(100, 5, 1);
        for (int y = 0; y < 5; y++) {
            pix.SetPixel(3, y, 1);
            pix.SetPixel(40, y, 1);
            pix.SetPixel(99, y, 1);
        }
        Box box = Box.Create(10, 0, 20, 5);   // columns 10..29, no fg
        foreach (int flag in Flags) {
            Assert.False(pix.ScanForForeground(box, flag, out int loc));
            Assert.Equal(0, loc);
        }
        // Box ending exactly on a fg column at a word boundary
        Assert.True(pix.ScanForForeground(Box.Create(10, 0, 31, 5), L.L_FROM_RIGHT, out int r));
        Assert.Equal(40, r);
    }

    [Fact]
    public void ScanForForeground_Errors()
    {
        Assert.Throws<LeptonicaArgumentException>(() =>
            Pix.Create(8, 8, 8).ScanForForeground(null, L.L_FROM_LEFT, out _));
        Assert.Throws<LeptonicaArgumentException>(() =>
            Pix.Create(8, 8, 1).ScanForForeground(null, 99, out _));
        Assert.Throws<LeptonicaArgumentException>(() =>
            Pix.Create(8, 8, 1).ScanForForeground(Box.Create(20, 20, 5, 5), L.L_FROM_LEFT, out _));
    }

    [Fact]
    public void ClipToForeground_MatchesReference()
    {
        var rng = new Random(77);
        foreach (int w in Widths) {
            for (int iter = 0; iter < 40; iter++) {
                int h = 1 + rng.Next(40);
                Pix pix = RandomPix(rng, w, h, iter % 4);
                int minx = w, maxx = -1, miny = h, maxy = -1;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (Bit(pix, x, y) != 0) {
                            minx = Math.Min(minx, x); maxx = Math.Max(maxx, x);
                            miny = Math.Min(miny, y); maxy = Math.Max(maxy, y);
                        }
                pix.ClipToForeground(out Pix? clipped, out Box? box);
                if (maxx < 0) {
                    Assert.Null(clipped);
                    Assert.Null(box);
                    continue;
                }
                Assert.NotNull(box);
                box!.GetGeometry(out int bx, out int by, out int bw, out int bh);
                Assert.Equal((minx, miny, maxx - minx + 1, maxy - miny + 1), (bx, by, bw, bh));
            }
        }
    }

    // Reference for pixScanForEdge: original column-major / row-major sums.
    private static bool RefEdge(Pix pix, Box? box, int low, int high, int maxw, int flag, out int ploc)
    {
        ploc = 0;
        int w = pix.Width, h = pix.Height;
        int bx = 0, by = 0, bw = w, bh = h;
        if (box != null) {
            Box c = box.ClipToRectangleOrNull(w, h)!;
            c.GetGeometry(out bx, out by, out bw, out bh);
        }
        int xs = bx, ys = by, xe = bx + bw - 1, ye = by + bh - 1;
        bool horiz = flag == L.L_FROM_LEFT || flag == L.L_FROM_RIGHT;
        bool rev = flag == L.L_FROM_RIGHT || flag == L.L_FROM_BOT;
        int a0 = horiz ? xs : ys, a1 = horiz ? xe : ye;
        int found = 0, loc = 0;
        for (int i = rev ? a1 : a0; rev ? i >= a0 : i <= a1; i += rev ? -1 : 1) {
            int sum = 0;
            if (horiz)
                for (int y = ys; y <= ye; y++) sum += Bit(pix, i, y);
            else
                for (int x = xs; x <= xe; x++) sum += Bit(pix, x, i);
            if (found == 0 && sum < low)
                continue;
            if (found == 0) { found = 1; loc = i; }
            if (sum >= high) {
                if ((rev ? loc - i : i - loc) < maxw) { ploc = loc; return true; }
                return false;
            }
        }
        return false;
    }

    [Fact]
    public void ScanForEdge_MatchesReference()
    {
        var rng = new Random(5);
        foreach (int w in Widths) {
            for (int iter = 0; iter < 30; iter++) {
                int h = 1 + rng.Next(40);
                Pix pix = RandomPix(rng, w, h, iter % 2 == 0 ? 2 : 3);
                for (int k = 0; k < 4; k++) {
                    Box? box = RandomBox(rng, w, h);
                    int low = 1 + rng.Next(4), high = low + rng.Next(6), maxw = 1 + rng.Next(10);
                    foreach (int flag in Flags) {
                        bool exp = RefEdge(pix, box, low, high, maxw, flag, out int el);
                        bool got = pix.ScanForEdge(box, low, high, maxw, 1, flag, out int gl);
                        Assert.Equal(exp, got);
                        Assert.Equal(el, gl);
                    }
                }
            }
        }
    }

    [Fact]
    public void CountByRowColumnAndInRect_MatchReference()
    {
        var rng = new Random(99);
        foreach (int w in Widths) {
            for (int iter = 0; iter < 30; iter++) {
                int h = 1 + rng.Next(40);
                Pix pix = RandomPix(rng, w, h, iter % 3 == 0 ? 2 : 3);
                for (int k = 0; k < 5; k++) {
                    Box? box = RandomBox(rng, w, h);
                    int bx = 0, by = 0, bw = w, bh = h;
                    if (box != null)
                        box.ClipToRectangleOrNull(w, h)!.GetGeometry(out bx, out by, out bw, out bh);

                    Numa rows = pix.CountByRow(box);
                    Assert.Equal(bh, rows.Count);
                    for (int y = 0; y < bh; y++) {
                        int exp = 0;
                        for (int x = bx; x < bx + bw; x++) exp += Bit(pix, x, by + y);
                        Assert.Equal(exp, rows.GetIValue(y));
                    }

                    Numa cols = pix.CountByColumn(box);
                    Assert.Equal(bw, cols.Count);
                    for (int x = 0; x < bw; x++) {
                        int exp = 0;
                        for (int y = by; y < by + bh; y++) exp += Bit(pix, bx + x, y);
                        Assert.Equal(exp, cols.GetIValue(x));
                    }

                    int total = 0;
                    for (int y = by; y < by + bh; y++)
                        for (int x = bx; x < bx + bw; x++) total += Bit(pix, x, y);
                    Assert.Equal(total, pix.CountPixelsInRect(box, null));
                }
            }
        }
    }
}
