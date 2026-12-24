using System;
using System.Collections.Generic;
using Leptonica;

namespace RasterGuard;

/// <summary>One operation of the audit, run on an input image of one depth.</summary>
/// <param name="Name">Name shown in the report.</param>
/// <param name="Depth">Depth of the input image.</param>
/// <param name="Run">Runs the operation on the inputs of a case.</param>
internal sealed record Operation(string Name, int Depth, Action<Inputs> Run);

/// <summary>The inputs of one case: two random images of the same size and depth, and a random source.</summary>
/// <param name="P">The first input image.</param>
/// <param name="Q">The second input image.</param>
/// <param name="Rng">Random source seeded from the case number.</param>
internal sealed record Inputs(Pix P, Pix Q, Random Rng)
{
    /// <summary>Hashes of the results that are not rasters (encoded files, float images), in the order recorded.</summary>
    public List<ulong> Records { get; } = new();

    /// <summary>Records the bytes of a result that is not a raster, for the comparison of the simd mode.</summary>
    public void Record(ReadOnlySpan<byte> bytes) => Records.Add(Fnv.Hash(bytes));

    /// <summary>Records the values of a result that is not a raster, for the comparison of the simd mode.</summary>
    public void Record(float[] values) => Record(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));

    /// <summary>Records the values of a result that is not a raster, for the comparison of the simd mode.</summary>
    public void Record(double[] values) => Record(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));

    /// <summary>A random integer in [lo, hi].</summary>
    public int Next(int lo, int hi) => Rng.Next(lo, hi + 1);

    /// <summary>A random element of the list.</summary>
    public T Pick<T>(IReadOnlyList<T> items) => items[Rng.Next(items.Count)];

    /// <summary>
    /// Runs one step of an operation; if the library rejects its parameters (as the C function
    /// would by returning an error), the next steps still run. Other exceptions propagate.
    /// </summary>
    public void Try(Action step)
    {
        try {
            step();
        } catch (Exception e) when (Program.IsRejection(e)) {
        }
    }
}

/// <summary>The operations that write pixel data, grouped by input depth.</summary>
internal static class Operations
{
    /// <summary>Brick sizes for binary morphology: small, around one word, and past the 32-pixel DWA border.</summary>
    private static readonly int[] BrickSizes = { 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 21, 25, 31, 32, 33, 51, 63, 64, 65, 100 };

    /// <summary>Odd sizes for grayscale morphology and rank filters.</summary>
    private static readonly int[] OddSizes = { 1, 3, 5, 7, 9, 11, 15, 21, 31 };

    /// <summary>Scale factors below and above 1, including the special cases 0.5, 0.25, 2 and 4.</summary>
    private static readonly float[] ScaleFactors = { 0.07f, 0.13f, 0.25f, 0.3f, 0.5f, 0.6f, 0.7f, 0.99f, 1.0f, 1.3f, 1.5f, 2.0f, 2.5f, 3.0f, 4.0f };

    /// <summary>Factors accepted by ScaleToGray and ScaleToGrayFast.</summary>
    private static readonly float[] GrayFactors = { 0.04f, 0.0625f, 0.08f, 0.125f, 0.15f, 0.1667f, 0.2f, 0.25f, 0.3f, 0.3333f, 0.4f, 0.5f, 0.7f, 0.9f };

    /// <summary>Rotation angles in radians, small and large.</summary>
    private static readonly float[] Angles = { 0.001f, -0.02f, 0.05f, -0.15f, 0.3f, 0.7f, -1.2f, 2.0f };

    /// <summary>Border widths around one word and around the DWA border of 32 pixels.</summary>
    private static readonly int[] Borders = { 1, 2, 7, 31, 32, 33, 64 };

    /// <summary>The sixteen rasterop codes.</summary>
    private static readonly int[] RopCodes = BuildRopCodes();

    /// <summary>The rasterop codes that do not use a source image.</summary>
    private static readonly int[] DestOnlyRopCodes = { L.PIX_CLR, L.PIX_SET, L.PIX_NOT(L.PIX_DST), L.PIX_DST };

    private static readonly Sel[] HmtSels = {
        Sel.CreateFromString("xxx" + "oCo" + "xxx", 3, 3, "hline"),
        Sel.CreateFromString("ooo" + "oX " + "   ", 3, 3, "corner"),
        Sel.CreateFromString(" x   " + "x o x" + "  C  " + "x o x" + "   x ", 5, 5, "sparse"),
    };

    private static readonly string[] Sequences = {
        "o3.3 + c5.2 + d1.4 + e2.2",
        "d21.1 + e1.21 + o33.1 + c1.33",
        "c7.7 + r12 + x2",
        "b32 + o1.3 + r11 + x4",
        "e35.2 + d2.35",
    };

    /// <summary>All operations of the audit.</summary>
    /// <summary>The depths the operations of <see cref="AddCommon"/> run at.</summary>
    private static readonly int[] CommonDepths = { 1, 2, 4, 8, 16, 32 };

    /// <summary>Sizes of the 3x3 gray morphology: its only sizes, each with its own vector loop.</summary>
    private static readonly (int H, int V)[] Gray3Sizes = { (1, 3), (3, 1), (3, 3) };

    public static IReadOnlyList<Operation> All { get; } = Build();

    private static int[] BuildRopCodes()
    {
        int s = L.PIX_SRC, d = L.PIX_DST;
        return new[] {
            L.PIX_CLR, L.PIX_SET, s, L.PIX_NOT(s), L.PIX_NOT(d),
            s | d, s & d, s ^ d, L.PIX_NOT(s) | d, L.PIX_NOT(s) & d,
            s | L.PIX_NOT(d), s & L.PIX_NOT(d), L.PIX_NOT(s | d), L.PIX_NOT(s & d), L.PIX_NOT(s ^ d), d,
        };
    }

    private static List<Operation> Build()
    {
        var ops = new List<Operation>();
        AddBinary(ops);
        AddGray(ops);
        AddColor(ops);
        foreach (int depth in CommonDepths)
            AddCommon(ops, depth);
        AddVectorPaths(ops);
        return ops;
    }

    private static void AddBinary(List<Operation> ops)
    {
        void Op(string name, Action<Inputs> run) => ops.Add(new Operation(name, 1, run));

        AddBrick(Op, "DilateBrick", Pix.DilateBrick);
        AddBrick(Op, "ErodeBrick", Pix.ErodeBrick);
        AddBrick(Op, "OpenBrick", Pix.OpenBrick);
        AddBrick(Op, "CloseBrick", Pix.CloseBrick);
        AddBrick(Op, "CloseSafeBrick", Pix.CloseSafeBrick);
        AddBrick(Op, "DilateCompBrick", Pix.DilateCompBrick);
        AddBrick(Op, "ErodeCompBrick", Pix.ErodeCompBrick);
        AddBrick(Op, "OpenCompBrick", Pix.OpenCompBrick);
        AddBrick(Op, "CloseCompBrick", Pix.CloseCompBrick);
        AddBrick(Op, "DilateBrickDwa", Pix.DilateBrickDwa);
        AddBrick(Op, "ErodeBrickDwa", Pix.ErodeBrickDwa);
        AddBrick(Op, "OpenBrickDwa", Pix.OpenBrickDwa);
        AddBrick(Op, "CloseBrickDwa", Pix.CloseBrickDwa);
        AddBrick(Op, "DilateCompBrickDwa", Pix.DilateCompBrickDwa);
        AddBrick(Op, "ErodeCompBrickDwa", Pix.ErodeCompBrickDwa);
        AddBrick(Op, "OpenCompBrickDwa", Pix.OpenCompBrickDwa);
        AddBrick(Op, "CloseCompBrickDwa", Pix.CloseCompBrickDwa);
        AddBrick(Op, "DilateCompBrickExtendDwa", Pix.DilateCompBrickExtendDwa);

        Op("HMT", c => {
            foreach (Sel sel in HmtSels)
                c.Try(() => Pix.HMT(null, c.P, sel));
        });
        Op("MorphSequence", c => c.P.MorphSequence(c.Pick(Sequences), 0));
        Op("MorphCompSequence", c => c.P.MorphCompSequence(c.Pick(Sequences), 0));
        Op("MorphSequenceDwa", c => c.P.MorphSequenceDwa(c.Pick(Sequences), 0));

        Op("RasteropIP", c => c.P.RasteropIP(c.Next(-40, 40), c.Next(-5, 5), L.L_BRING_IN_WHITE));
        Op("RasteropHip", c => c.P.RasteropHip(c.Next(-2, c.P.Height), c.Next(0, c.P.Height + 2), c.Next(-70, 70), L.L_BRING_IN_BLACK));
        Op("RasteropVip", c => c.P.RasteropVip(c.Next(-2, c.P.Width), c.Next(0, c.P.Width + 2), c.Next(-10, 10), L.L_BRING_IN_WHITE));
        Op("Subtract", c => { Pix.Subtract(null, c.P, c.Q); Pix.Subtract(c.P, c.P, c.Q); });

        Op("ScaleBinary", c => c.P.ScaleBinary(c.Pick(ScaleFactors), c.Pick(ScaleFactors)));
        Op("ScaleToGray", c => c.P.ScaleToGray(c.Pick(GrayFactors)));
        Op("ScaleToGrayFast", c => c.P.ScaleToGrayFast(c.Pick(GrayFactors)));
        Op("ScaleToGray2/4/8", c => { c.Try(() => c.P.ScaleToGray2()); c.Try(() => c.P.ScaleToGray4()); c.Try(() => c.P.ScaleToGray8()); });
        Op("ReduceBinary2", c => c.P.ReduceBinary2());
        Op("ReduceRankBinary2", c => c.P.ReduceRankBinary2(c.Next(1, 4)));
        Op("ReduceRankBinaryCascade", c => c.P.ReduceRankBinaryCascade(c.Next(1, 4), c.Next(0, 4), c.Next(0, 4), c.Next(0, 4)));
        Op("ExpandBinaryPower2", c => c.P.ExpandBinaryPower2(c.Pick(new[] { 1, 2, 4, 8, 16 })));
        Op("HShear/VShear", c => {
            float a = c.Pick(Angles) * 0.5f;
            c.Try(() => Pix.HShear(null, c.P, c.Next(0, c.P.Height), a, L.L_BRING_IN_WHITE));
            c.Try(() => Pix.VShear(null, c.P, c.Next(0, c.P.Width), a, L.L_BRING_IN_BLACK));
        });

        Op("SeedfillBinary", c => {
            Pix seed = Pix.And(null, c.P, c.Q);
            c.Try(() => Pix.SeedfillBinary(null, seed, c.P, 4));
            c.Try(() => Pix.SeedfillBinary(null, seed, c.P, 8));
            c.Try(() => Pix.SeedfillBinaryRestricted(null, seed, c.P, 8, c.Next(0, 10), c.Next(0, 10)));
        });
        Op("ConnComp", c => {
            c.Try(() => c.P.ConnComp(out Pixa _, 4));
            c.Try(() => c.P.ConnComp(out Pixa _, 8));
            c.Try(() => c.P.ConnCompBB(8));
        });
        Op("DistanceFunction", c => {
            c.Try(() => c.P.DistanceFunction(4, 8, L.L_BOUNDARY_BG));
            c.Try(() => c.P.DistanceFunction(8, 16, L.L_BOUNDARY_FG));
        });
        Op("CountPixels", c => c.P.CountPixels(null));
        Op("FindSkew/Deskew", c => { c.Try(() => c.P.FindSkew(out float _, out float _)); c.Try(() => c.P.Deskew(0)); });
        Op("GenerateHalftoneMask", c => c.P.GenerateHalftoneMask(out Pix _, out bool _, null));
        Op("GetRegionsBinary", c => c.P.GetRegionsBinary(out Pix _, out Pix _, out Pix _, null));
        Op("ConvertTo8/32 (1 bpp)", c => { c.Try(() => c.P.ConvertTo8(false)); c.Try(() => c.P.ConvertTo8(true)); c.Try(() => c.P.ConvertTo32()); });

        AddCodec(Op, "Tiff G4", p => Pix.WriteMemTiff(p, L.IFF_TIFF_G4));
        AddCodec(Op, "Tiff G3", p => Pix.WriteMemTiff(p, L.IFF_TIFF_G3));
        AddCodec(Op, "Tiff PackBits", p => Pix.WriteMemTiff(p, L.IFF_TIFF_PACKBITS));
    }

    private static void AddGray(List<Operation> ops)
    {
        void Op(string name, Action<Inputs> run) => ops.Add(new Operation(name, 8, run));

        Op("ScaleLI (8)", c => c.P.ScaleLI(c.Pick(ScaleFactors), c.Pick(ScaleFactors)));
        Op("ScaleGrayLI", c => c.P.ScaleGrayLI(c.Pick(ScaleFactors), c.Pick(ScaleFactors)));
        Op("ScaleGray2xLI", c => c.P.ScaleGray2xLI());
        Op("ThresholdToBinary", c => c.P.ThresholdToBinary(c.Next(1, 255)));
        Op("ConvertTo1", c => c.P.ConvertTo1(c.Next(1, 255)));
        Op("DitherToBinary", c => c.P.DitherToBinary());
        Op("OtsuAdaptiveThreshold", c => c.P.OtsuAdaptiveThreshold(c.Next(16, 64), c.Next(16, 64), c.Next(0, 2), c.Next(0, 2), 0.1f, out Pix _, out Pix _));
        Op("SauvolaBinarize", c => c.P.SauvolaBinarize(c.Next(2, 15), 0.35f, c.Next(0, 1), out Pix _, out Pix _, out Pix _, out Pix _));
        Op("SauvolaBinarizeTiled", c => c.P.SauvolaBinarizeTiled(c.Next(2, 15), 0.35f, c.Next(1, 3), c.Next(1, 3), out Pix _, out Pix _));
        Op("AdaptThresholdToBinary", c => c.P.AdaptThresholdToBinary(null, 1.0f));
        Op("BackgroundNormSimple (8)", c => c.P.BackgroundNormSimple(null, null));
        Op("ContrastNorm", c => Pix.ContrastNorm(null, c.P, c.Next(5, 30), c.Next(5, 30), 40, c.Next(0, 2), c.Next(0, 2)));
        Op("BlockconvGray", c => c.P.BlockconvGray(null, c.Next(1, 20), c.Next(1, 20)));
        Op("BlockconvTiled", c => c.P.BlockconvTiled(c.Next(1, 10), c.Next(1, 10), c.Next(1, 3), c.Next(1, 3)));
        Op("Convolve", c => {
            L_Kernel kel = L_Kernel.CreateFromString(3, 3, 1, 1, "1 2 1 2 4 2 1 2 1");
            c.Try(() => c.P.Convolve(kel, 8, 1));
            c.Try(() => c.P.Convolve(kel, 16, 0));
            c.Try(() => c.P.Convolve(kel, 32, 0));
        });
        Op("DilateGray/ErodeGray", c => {
            c.Try(() => c.P.DilateGray(c.Pick(OddSizes), c.Pick(OddSizes)));
            c.Try(() => c.P.ErodeGray(c.Pick(OddSizes), c.Pick(OddSizes)));
        });
        Op("OpenGray/CloseGray", c => {
            c.Try(() => c.P.OpenGray(c.Pick(OddSizes), c.Pick(OddSizes)));
            c.Try(() => c.P.CloseGray(c.Pick(OddSizes), c.Pick(OddSizes)));
        });
        Op("SeedfillGray", c => {
            Pix seed = Pix.Copy(null, c.Q);
            c.Try(() => seed.SeedfillGray(c.P, 4));
            seed = Pix.Copy(null, c.Q);
            c.Try(() => seed.SeedfillGray(c.P, 8));
        });
        Op("RotateAMGray", c => c.P.RotateAMGray(c.Pick(Angles), 255));
        Op("ConvertTo32 (8)", c => c.P.ConvertTo32());
        Op("ThresholdToValue", c => Pix.ThresholdToValue(null, c.P, c.Next(0, 255), c.Next(0, 255)));

        AddCodec(Op, "Jpeg (8)", p => Pix.WriteMemJpeg(p, 75, 0));
        AddCodec(Op, "Tiff Zip (8)", p => Pix.WriteMemTiff(p, L.IFF_TIFF_ZIP));
        AddCodec(Op, "Tiff Lzw (8)", p => Pix.WriteMemTiff(p, L.IFF_TIFF_LZW));
        AddCodec(Op, "Gif (8)", p => Pix.WriteMem(p, L.IFF_GIF));
    }

    private static void AddColor(List<Operation> ops)
    {
        void Op(string name, Action<Inputs> run) => ops.Add(new Operation(name, 32, run));

        Op("ScaleLI (32)", c => c.P.ScaleLI(c.Pick(ScaleFactors), c.Pick(ScaleFactors)));
        Op("ScaleColorLI", c => c.P.ScaleColorLI(c.Pick(ScaleFactors), c.Pick(ScaleFactors)));
        Op("ConvertTo8 (32)", c => c.P.ConvertTo8(false));
        Op("ConvertRGBToGray", c => { c.P.ConvertRGBToGray(0.3f, 0.5f, 0.2f); c.P.ConvertRGBToLuminance(); });
        Op("BackgroundNormSimple (32)", c => c.P.BackgroundNormSimple(null, null));
        Op("RankFilter (32)", c => c.P.RankFilter(c.Pick(OddSizes), c.Pick(OddSizes), 0.5f));

        AddCodec(Op, "Jpeg (32)", p => Pix.WriteMemJpeg(p, 75, 0));
        AddCodec(Op, "Tiff Zip (32)", p => Pix.WriteMemTiff(p, L.IFF_TIFF_ZIP));
        AddCodec(Op, "WebP (32)", p => Pix.WriteMem(p, L.IFF_WEBP));
    }

    /// <summary>Operations that take any depth (those that do not take one turn it down).</summary>
    private static void AddCommon(List<Operation> ops, int depth)
    {
        void Op(string name, Action<Inputs> run) => ops.Add(new Operation($"{name} ({depth})", depth, run));

        Op("Rasterop", c => {
            Pix dst = Pix.Copy(null, c.P);
            for (int k = 0; k < 4; k++) {
                int w = c.P.Width, h = c.P.Height;
                c.Try(() => dst.Rasterop(c.Next(-40, w + 5), c.Next(-3, h + 2), c.Next(0, w + 40), c.Next(0, h + 3),
                                         c.Pick(RopCodes), c.Q, c.Next(-40, w + 5), c.Next(-3, h + 2)));
                c.Try(() => dst.Rasterop(0, 0, w, h, c.Pick(RopCodes), c.Q, c.Next(-1, 1), 0));
                // Source and destination in the same image, as in shifts done in place.
                c.Try(() => dst.Rasterop(c.Next(-5, w), c.Next(-1, h), c.Next(0, w), c.Next(0, h), c.Pick(RopCodes), dst, c.Next(-5, w), c.Next(-1, h)));
                c.Try(() => dst.Rasterop(c.Next(-5, w), c.Next(-1, h), c.Next(0, w + 5), c.Next(0, h + 1), c.Pick(DestOnlyRopCodes), null, 0, 0));
            }
        });
        Op("Rasterop from smaller", c => {
            Pix dst = Pix.Copy(null, c.P);
            int sw = c.Next(1, c.P.Width), sh = c.Next(1, c.P.Height);
            Pix small = c.Q.ClipRectangle(Box.Create(0, 0, sw, sh), out Box? _) ?? c.Q;
            c.Try(() => dst.Rasterop(c.Next(-10, c.P.Width), c.Next(-2, c.P.Height), c.Next(0, c.P.Width + 40), c.Next(0, c.P.Height + 3),
                                     c.Pick(RopCodes), small, c.Next(-10, sw), c.Next(-2, sh)));
            c.Try(() => small.Rasterop(c.Next(-10, sw), c.Next(-2, sh), c.Next(0, sw + 40), c.Next(0, sh + 3),
                                       c.Pick(RopCodes), c.P, c.Next(-10, c.P.Width), c.Next(-2, c.P.Height)));
        });
        Op("Invert/Or/And/Xor", c => {
            c.Try(() => Pix.Invert(null, c.P));
            c.Try(() => Pix.Or(null, c.P, c.Q));
            c.Try(() => Pix.And(null, c.P, c.Q));
            c.Try(() => Pix.Xor(null, c.P, c.Q));
            Pix d = Pix.Copy(null, c.P);
            c.Try(() => Pix.Invert(d, d));
            c.Try(() => Pix.Or(d, d, c.Q));
            c.Try(() => Pix.And(d, d, c.Q));
            c.Try(() => Pix.Xor(d, d, c.Q));
        });
        Op("AddBorder/RemoveBorder", c => {
            int b = c.Pick(Borders);
            Pix big = c.P.AddBorder(b, 0);
            c.Try(() => big.RemoveBorder(b));
            c.Try(() => big.RemoveBorder(c.Next(0, b + 3)));
            Pix g = c.P.AddBorderGeneral(c.Pick(Borders), c.Pick(Borders), c.Pick(Borders), c.Pick(Borders), 0);
            c.Try(() => g.RemoveBorderGeneral(c.Next(0, 40), c.Next(0, 40), c.Next(0, 40), c.Next(0, 40)));
            big.SetOrClearBorder(b, b, b, b, L.PIX_SET);
            c.Try(() => c.P.RemoveBorderGeneral(c.Next(0, 3), c.Next(0, 3), c.Next(0, 3), c.Next(0, 3)));
        });
        Op("Copy/ClipRectangle", c => {
            Pix.Copy(null, c.P);
            Pix.Copy(Pix.Copy(null, c.Q), c.P);
            c.Try(() => c.P.ClipRectangle(Box.Create(c.Next(-5, c.P.Width), c.Next(-5, c.P.Height), c.Next(1, c.P.Width + 5), c.Next(1, c.P.Height + 5)), out Box? _));
        });
        Op("RotateOrth", c => {
            c.Try(() => c.P.RotateOrth(1));
            c.Try(() => c.P.RotateOrth(2));
            c.Try(() => c.P.RotateOrth(3));
            c.Try(() => c.P.Rotate90(1));
            c.Try(() => c.P.Rotate90(-1));
            c.Try(() => Pix.Rotate180(null, c.P));
        });
        Op("Rotate", c => {
            float a = c.Pick(Angles);
            c.Try(() => c.P.Rotate(a, L.L_ROTATE_SAMPLING, L.L_BRING_IN_WHITE, 0, 0));
            c.Try(() => c.P.Rotate(a, L.L_ROTATE_SHEAR, L.L_BRING_IN_WHITE, 0, 0));
            c.Try(() => c.P.Rotate(a, L.L_ROTATE_AREA_MAP, L.L_BRING_IN_BLACK, 0, 0));
            c.Try(() => c.P.RotateShear(c.Next(0, c.P.Width), c.Next(0, c.P.Height), a * 0.3f, L.L_BRING_IN_WHITE));
            c.Try(() => c.P.RotateShearCenter(a * 0.3f, L.L_BRING_IN_BLACK));
        });
        if (depth != 1) {
            Op("RotateAM", c => c.P.RotateAM(c.Pick(Angles), L.L_BRING_IN_WHITE));
            Op("RasteropHip/Vip", c => {
                Pix d = Pix.Copy(null, c.P);
                c.Try(() => d.RasteropHip(c.Next(-2, d.Height), c.Next(0, d.Height + 2), c.Next(-70, 70), L.L_BRING_IN_BLACK));
                c.Try(() => d.RasteropVip(c.Next(-2, d.Width), c.Next(0, d.Width + 2), c.Next(-10, 10), L.L_BRING_IN_WHITE));
            });
        }
        Op("Scale", c => c.P.Scale(c.Pick(ScaleFactors), c.Pick(ScaleFactors)));
        Op("ScaleBySampling", c => c.P.ScaleBySampling(c.Pick(ScaleFactors), c.Pick(ScaleFactors)));
        Op("ScaleToSize", c => c.P.ScaleToSize(c.Next(1, 2 * c.P.Width), c.Next(1, 2 * c.P.Height)));
        Op("ExpandReplicate", c => c.P.ExpandReplicate(c.Next(1, 5)));
        if (depth != 1) {
            Op("ScaleAreaMap", c => c.P.ScaleAreaMap(c.Pick(ScaleFactors), c.Pick(ScaleFactors)));
            Op("ScaleAreaMap2", c => c.P.ScaleAreaMap2());
            Op("ScaleSmooth", c => c.P.ScaleSmooth(c.Pick(ScaleFactors), c.Pick(ScaleFactors)));
            Op("ScaleGeneral", c => c.P.ScaleGeneral(c.Pick(ScaleFactors), c.Pick(ScaleFactors), 0.2f, 1));
            Op("Blockconv", c => c.P.Blockconv(c.Next(1, 20), c.Next(1, 20)));
            Op("UnsharpMasking", c => { c.Try(() => c.P.UnsharpMasking(1, 0.3f)); c.Try(() => c.P.UnsharpMasking(c.Next(2, 6), 0.5f)); });
        }
        if (depth == 8)
            Op("RankFilter", c => c.P.RankFilter(c.Pick(OddSizes), c.Pick(OddSizes), (float)c.Rng.NextDouble()));

        AddCodec(Op, "Png", p => Pix.WriteMemPng(p, 0.0f));
        AddCodec(Op, "Tiff", p => Pix.WriteMemTiff(p, L.IFF_TIFF));
        AddCodec(Op, "Bmp", p => Pix.WriteMem(p, L.IFF_BMP));
        AddCodec(Op, "Pnm", p => Pix.WriteMem(p, L.IFF_PNM));
    }

    /// <summary>
    /// The functions with a vector path that no other group reaches, for the simd mode; each records the results that
    /// are not rasters (float images, a yes or no) so that the two runs compare them too.
    /// </summary>
    private static void AddVectorPaths(List<Operation> ops)
    {
        void Op(int depth, string name, Action<Inputs> run) => ops.Add(new Operation($"{name} ({depth})", depth, run));

        Op(1, "Convert1To8", c => { c.Try(() => Pix.Convert1To8(null, c.P, 0, 255)); c.Try(() => Pix.Convert1To8(null, c.P, 200, 7)); });
        Op(1, "ScaleToGray3/6/16", c => { c.Try(() => c.P.ScaleToGray3()); c.Try(() => c.P.ScaleToGray6()); c.Try(() => c.P.ScaleToGray16()); });
        Op(1, "AffineSampled", c => c.P.AffineSampled(RandomAffine(c), L.L_BRING_IN_WHITE));

        Op(8, "SobelEdgeFilter", c => {
            c.Try(() => c.P.SobelEdgeFilter(L.L_HORIZONTAL_EDGES));
            c.Try(() => c.P.SobelEdgeFilter(L.L_VERTICAL_EDGES));
            c.Try(() => c.P.SobelEdgeFilter(L.L_ALL_EDGES));
        });
        Op(8, "UnsharpMaskingGray2D", c => c.P.UnsharpMaskingGray2D(c.Next(1, 4), 0.4f));
        Op(8, "Gray3 morphology", c => {
            foreach ((int h, int v) in Gray3Sizes) {
                c.Try(() => c.P.DilateGray3(h, v));
                c.Try(() => c.P.ErodeGray3(h, v));
                c.Try(() => c.P.OpenGray3(h, v));
                c.Try(() => c.P.CloseGray3(h, v));
            }
        });
        Op(8, "Gray arithmetic", c => {
            c.Try(() => Pix.AddGray(null, c.P, c.Q));
            c.Try(() => Pix.SubtractGray(null, c.P, c.Q));
            c.Try(() => Pix.MinOrMax(null, c.P, c.Q, L.L_CHOOSE_MIN));
            c.Try(() => Pix.MinOrMax(null, c.P, c.Q, L.L_CHOOSE_MAX));
            c.Try(() => c.P.AbsDifference(c.Q));
            Pix d = Pix.Copy(null, c.P);
            c.Try(() => d.AddConstantGray(c.Next(-80, 80)));
            c.Try(() => d.MultConstantGray(1.7f));
        });
        Op(8, "Convert8To32/16", c => {
            c.Try(() => c.P.Convert8To32());
            c.Try(() => c.P.Convert8To16(c.Next(0, 8)));
            c.Try(() => c.P.ConvertTo16());
            c.Try(() => c.P.ConvertGrayToFalseColor(1.0f));
        });
        Op(8, "FPix", c => {
            FPix f = c.P.ConvertToFPix(1), g = c.Q.ConvertToFPix(1);
            c.Record(f.Data);
            c.Try(() => c.Record(FPix.LinearCombination(null, f, g, 0.7f, -1.3f).Data));
            FPix h = c.P.ConvertToFPix(1);
            c.Try(() => { h.AddMultConstant(3.5f, 0.25f); c.Record(h.Data); });
            c.Try(() => c.Record(f.Convolve(L_Kernel.CreateFromString(3, 3, 1, 1, "1 2 1 2 4 2 1 2 1"), 1).Data));
            c.Try(() => f.ConvertToPix(8, L.L_CLIP_TO_ZERO, 0));
            c.Try(() => f.ConvertToPix(16, L.L_TAKE_ABSVAL, 0));
            c.Try(() => c.Record(c.P.ConvertToDPix(1).Data));
        });
        Op(8, "Equal", c => {
            Pix copy = Pix.Copy(null, c.P);
            c.Record(new[] { (byte)(Pix.Equal(c.P, copy) ? 1 : 0), (byte)(Pix.Equal(c.P, c.Q) ? 1 : 0) });
        });
        Op(8, "AffineSampled", c => c.P.AffineSampled(RandomAffine(c), L.L_BRING_IN_BLACK));
        Op(8, "ScaleGray4xLI", c => c.P.ScaleGray4xLI());
        Op(16, "Convert16To8", c => {
            c.Try(() => c.P.Convert16To8(L.L_LS_BYTE));
            c.Try(() => c.P.Convert16To8(L.L_MS_BYTE));
            c.Try(() => c.P.Convert16To8(L.L_CLIP_TO_FF));
        });

        Op(32, "RGB to gray and value", c => {
            c.Try(() => c.P.ConvertRGBToValue());
            c.Try(() => c.P.ConvertRGBToGrayFast());
            c.Try(() => c.P.ConvertRGBToGrayArb(0.25f, 0.6f, 0.15f));
        });
        Op(32, "RGB components", c => {
            Pix d = Pix.Copy(null, c.P);
            foreach (int comp in new[] { L.COLOR_RED, L.COLOR_GREEN, L.COLOR_BLUE, L.L_ALPHA_CHANNEL }) {
                Pix? part = null;
                c.Try(() => part = c.Q.GetRGBComponent(comp));
                if (part != null)
                    c.Try(() => d.SetRGBComponent(part, comp));
            }
        });
        Op(32, "RGB arithmetic", c => { c.Try(() => c.P.AddRGB(c.Q)); c.Try(() => c.P.AbsDifference(c.Q)); });
        Op(32, "RGB colour spaces", c => { c.Try(() => Pix.ConvertRGBToHSV(null, c.P)); c.Try(() => Pix.ConvertRGBToYUV(null, c.P)); });
        Op(32, "EqualWithAlpha", c => {
            Pix copy = Pix.Copy(null, c.P);
            c.Record(new[] { (byte)(Pix.EqualWithAlpha(c.P, copy, true) ? 1 : 0), (byte)(Pix.EqualWithAlpha(c.P, c.Q, false) ? 1 : 0) });
        });
        Op(32, "AffineSampled", c => c.P.AffineSampled(RandomAffine(c), L.L_BRING_IN_WHITE));
        Op(32, "ScaleColor2x/4xLI", c => { c.Try(() => c.P.ScaleColor2xLI()); c.Try(() => c.P.ScaleColor4xLI()); });
        Op(32, "ColorMorph", c => c.P.ColorMorph(c.Pick(new[] { L.L_MORPH_DILATE, L.L_MORPH_ERODE, L.L_MORPH_OPEN, L.L_MORPH_CLOSE }), c.Pick(OddSizes), c.Pick(OddSizes)));
        AddCodec((name, run) => ops.Add(new Operation(name, 32, run)), "Jp2k (32)", p => Pix.WriteMemJp2k(p));
        AddCodec((name, run) => ops.Add(new Operation(name, 8, run)), "Jp2k (8)", p => Pix.WriteMemJp2k(p));
    }

    /// <summary>A random affine transform near the identity, with a shift and a small turn.</summary>
    private static float[] RandomAffine(Inputs c)
    {
        double a = (c.Rng.NextDouble() - 0.5) * 0.4;
        float cos = (float)Math.Cos(a), sin = (float)Math.Sin(a);
        return new[] { cos, -sin, c.Next(-5, 5), sin, cos, c.Next(-5, 5) };
    }

    private static void AddBrick(Action<string, Action<Inputs>> op, string name, Func<Pix?, Pix, int, int, Pix> brick)
    {
        op(name, c => {
            int hsize = c.Pick(BrickSizes), vsize = c.Pick(BrickSizes);
            c.Try(() => brick(null, c.P, hsize, vsize));
            // Into an existing image, and in place.
            brick(Pix.Copy(null, c.Q), c.P, hsize, vsize);
            Pix d = Pix.Copy(null, c.P);
            c.Try(() => brick(d, d, c.Pick(BrickSizes), c.Pick(BrickSizes)));
        });
    }

    /// <summary>Encodes the input with the normal allocator's rasters, then decodes it into guarded rasters.</summary>
    private static void AddCodec(Action<string, Action<Inputs>> op, string name, Func<Pix, byte[]> encode)
    {
        op("decode " + name, c => {
            byte[] data = encode(c.P);
            c.Record(data);
            c.Try(() => Pix.ReadMem(data));
        });
    }
}
