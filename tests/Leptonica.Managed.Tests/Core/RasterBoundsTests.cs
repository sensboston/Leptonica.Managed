using System;
using System.Collections.Generic;
using Leptonica;
using RasterGuard;

namespace Leptonica.Managed.Tests.Core;

/// <summary>
/// Checks that operations write only inside their arrays. Every raster made during a test is placed
/// between canary arrays on the pinned heap (see tools/RasterGuard), and the canaries are checked
/// after each operation, so a write past the end of a raster fails the test instead of silently
/// corrupting the managed heap. The full sweep over all operations and sizes is the RasterGuard tool.
/// </summary>
public class RasterBoundsTests
{
    /// <summary>Byte written around the destination of <c>WordsToPixelOrder</c> to detect stray stores.</summary>
    private const byte Guard = 0xEE;

    /// <summary>Bytes of guard after the destination; more than a 16-byte vector store can reach.</summary>
    private const int GuardBytes = 32;

    [Fact]
    public void WordsToPixelOrder_ReversesEachWordAndStaysInBounds()
    {
        var rng = new Random(5);
        for (int words = 0; words <= 40; words++) {
            uint[] src = new uint[words + 4];
            for (int i = 0; i < src.Length; i++)
                src[i] = (uint)rng.Next() ^ ((uint)rng.Next() << 16);
            byte[] dst = new byte[4 * words + GuardBytes];
            Array.Fill(dst, Guard);

            Pix.WordsToPixelOrder(src.AsSpan(0, words), dst.AsSpan(0, 4 * words));

            for (int i = 0; i < words; i++) {
                Assert.Equal((byte)(src[i] >> 24), dst[4 * i]);
                Assert.Equal((byte)(src[i] >> 16), dst[4 * i + 1]);
                Assert.Equal((byte)(src[i] >> 8), dst[4 * i + 2]);
                Assert.Equal((byte)src[i], dst[4 * i + 3]);
            }
            for (int i = 4 * words; i < dst.Length; i++)
                Assert.Equal(Guard, dst[i]);
        }
    }

    /// <summary>
    /// The fast 8 bpp path of Convolve reorders the bordered source raster in 16-byte steps; with a
    /// raster whose length is not a multiple of 4 words it stored up to 12 bytes past the end of its
    /// scratch array. The result must still match the scalar path for every such size.
    /// </summary>
    [Fact]
    public void Convolve8_FastPathMatchesScalarForRastersOfAnyLength()
    {
        var rng = new Random(11);
        L_Kernel kel = L_Kernel.CreateFromString(3, 3, 1, 1, "1 2 1 2 4 2 1 2 1");
        for (int w = 16; w <= 52; w++) {
            for (int h = 2; h <= 10; h++) {   // the 3 x 3 kernel needs a height of 2 for its mirrored border
                Pix s = RandomPix(rng, w, h, 8);
                Pix a = WithCanaries(() => s.Convolve(kel, 8, 1));
                Pix.ConvolveSimdEnabled = false;
                Pix b;
                try { b = s.Convolve(kel, 8, 1); } finally { Pix.ConvolveSimdEnabled = true; }
                Assert.Equal(b.Data, a.Data);
            }
        }
    }

    public static IEnumerable<object[]> Operations()
    {
        yield return Op("DilateBrickDwa", 1, (p, q) => Pix.DilateBrickDwa(null, p, 21, 3));
        yield return Op("ErodeCompBrickDwa", 1, (p, q) => Pix.ErodeCompBrickDwa(null, p, 33, 5));
        yield return Op("OpenBrick", 1, (p, q) => Pix.OpenBrick(null, p, 5, 9));
        yield return Op("CloseSafeBrick", 1, (p, q) => Pix.CloseSafeBrick(null, p, 7, 2));
        yield return Op("HMT", 1, (p, q) => Pix.HMT(null, p, Sel.CreateFromString("xxxoCoxxx", 3, 3, "hline")));
        yield return Op("SeedfillBinary", 1, (p, q) => Pix.SeedfillBinary(null, Pix.And(null, p, q), p, 8));
        yield return Op("ScaleToGray", 1, (p, q) => p.ScaleToGray(0.33f));
        yield return Op("ReduceRankBinaryCascade", 1, (p, q) => p.ReduceRankBinaryCascade(1, 2, 0, 0));
        yield return Op("ExpandBinaryPower2", 1, (p, q) => p.ExpandBinaryPower2(4));
        yield return Op("ConvertTo8", 1, (p, q) => p.ConvertTo8(false));
        yield return Op("ScaleLI", 8, (p, q) => p.ScaleLI(1.7f, 0.6f));
        yield return Op("ScaleAreaMap", 8, (p, q) => p.ScaleAreaMap(0.37f, 0.5f));
        yield return Op("RotateAM", 8, (p, q) => p.RotateAM(0.11f, L.L_BRING_IN_WHITE));
        yield return Op("Blockconv", 8, (p, q) => p.Blockconv(2, 2));
        yield return Op("DilateGray", 8, (p, q) => p.DilateGray(5, 3));
        yield return Op("ThresholdToBinary", 8, (p, q) => p.ThresholdToBinary(128));
        yield return Op("ScaleLI (32)", 32, (p, q) => p.ScaleLI(0.7f, 1.3f));
        yield return Op("ConvertTo8 (32)", 32, (p, q) => p.ConvertTo8(false));
        yield return Op("Rasterop (8)", 8, (p, q) => {
            Pix d = Pix.Copy(null, p);
            d.Rasterop(3, 1, p.Width, p.Height, L.PIX_SRC ^ L.PIX_DST, q, 0, 0);
            d.Rasterop(-5, 0, p.Width, p.Height, L.PIX_SRC | L.PIX_DST, q, 7, 0);
            return d;
        });
        yield return Op("Rasterop (1)", 1, (p, q) => {
            Pix d = Pix.Copy(null, p);
            d.Rasterop(13, 1, p.Width, p.Height, L.PIX_SRC & L.PIX_DST, q, 2, 0);
            d.Rasterop(1, 0, p.Width - 1, p.Height, L.PIX_SRC, d, 0, 0);
            return d;
        });
        yield return Op("AddBorder/RemoveBorder", 8, (p, q) => p.AddBorder(33, 0).RemoveBorder(31));
        yield return Op("RotateOrth", 32, (p, q) => p.RotateOrth(1));
        yield return Op("Png decode", 32, (p, q) => Pix.ReadMem(Pix.WriteMemPng(p, 0.0f)));
        yield return Op("Jpeg decode", 8, (p, q) => Pix.ReadMem(Pix.WriteMemJpeg(p, 75, 0)));
        yield return Op("Tiff G4 decode", 1, (p, q) => Pix.ReadMem(Pix.WriteMemTiff(p, L.IFF_TIFF_G4)));
    }

    /// <summary>Runs an operation on random images of widths 1..70 and several heights; no canary may change.</summary>
    [Theory]
    [MemberData(nameof(Operations))]
    public void Operation_WritesOnlyInsideRasters(string name, int depth, Func<Pix, Pix, Pix> op)
    {
        var rng = new Random(name.Length * 7919 + depth);
        foreach (int h in new[] { 1, 2, 3, 7, 16, 33 }) {
            for (int w = 1; w <= 70; w++) {
                WithCanaries(() => {
                    Pix p = RandomPix(rng, w, h, depth);
                    Pix q = RandomPix(rng, w, h, depth);
                    try {
                        return op(p, q);
                    } catch (Exception e) when (e is LeptonicaException or LeptonicaArgumentException) {
                        // Sizes the operation does not accept, as the C function would reject them.
                        return p;
                    }
                }, $"{name} on {w} x {h} x {depth}");
            }
        }
    }

    /// <summary>
    /// The vector paths of the float images write only inside their data: every FPix and DPix made
    /// during the operations is placed between canary arrays too, for widths 1..70.
    /// </summary>
    [Fact]
    public void FloatImageOperations_WriteOnlyInsideTheirData()
    {
        var rng = new Random(29);
        L_Kernel kel = L_Kernel.CreateFromString(3, 3, 1, 1, "1 2 1 2 4 2 1 2 1");
        foreach (int h in new[] { 1, 2, 3, 7 }) {
            for (int w = 1; w <= 70; w++) {
                Pix p = RandomPix(rng, w, h, 8), q = RandomPix(rng, w, h, 8);
                WithCanaries(() => {
                    FPix f = p.ConvertToFPix(1), g = q.ConvertToFPix(1);
                    FPix.LinearCombination(null, f, g, 0.7f, -1.3f);
                    g.AddMultConstant(3.5f, 0.25f);
                    if (h >= 2)
                        f.Convolve(kel, 1);
                    p.ConvertToDPix(1);
                    return f.ConvertToPix(8, L.L_CLIP_TO_ZERO, 0);
                }, $"float images on {w} x {h}");
            }
        }
    }

    /// <summary>A write of one float past the end of the data of a FPix is reported, so the check above is real.</summary>
    [Fact]
    public void AWritePastTheEndOfAFloatImageIsCaught()
    {
        var canaries = new CanaryRasters();
        FPix.SetDataAllocator(canaries.AllocateFloats);
        try {
            FPix f = FPix.Create(7, 3);
            ref float first = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(f.Data);
            System.Runtime.CompilerServices.Unsafe.Add(ref first, f.Data.Length) = 1.0f;
        } finally {
            FPix.SetDataAllocator(null);
        }
        Assert.NotEmpty(canaries.CheckAndReset());
    }

    private static object[] Op(string name, int depth, Func<Pix, Pix, Pix> op) => new object[] { name, depth, op };

    /// <summary>Runs <paramref name="run"/> with canaries around every raster and float image it makes and checks them.</summary>
    private static Pix WithCanaries(Func<Pix> run, string? what = null)
    {
        var canaries = new CanaryRasters();
        Pix result;
        Pix.SetRasterAllocator(canaries.Allocate);
        FPix.SetDataAllocator(canaries.AllocateFloats);
        DPix.SetDataAllocator(canaries.AllocateDoubles);
        try {
            result = run();
        } finally {
            Pix.SetRasterAllocator(null);
            FPix.SetDataAllocator(null);
            DPix.SetDataAllocator(null);
        }
        List<string> damage = canaries.CheckAndReset();
        Assert.True(damage.Count == 0, $"{what}: {string.Join("; ", damage)}");
        return result;
    }

    private static Pix RandomPix(Random rng, int w, int h, int depth)
    {
        Pix pix = Pix.Create(w, h, depth);
        uint[] data = pix.Data;
        for (int i = 0; i < data.Length; i++)
            data[i] = (uint)rng.Next() ^ ((uint)rng.Next() << 16);
        if (depth < 32)
            pix.SetPadBits(0);
        return pix;
    }
}
