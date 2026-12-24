using System;
using System.Reflection;
using Leptonica;

namespace Leptonica.Managed.Tests.Rop;

/// <summary>
/// The general (unaligned) low-level rasterop called with a source and dest that are both
/// word aligned, so that its source shift is 0: rasteropLow sends such rectangles to the
/// aligned blitters, but the general one keeps a branch for them (as roplow.c does), and its
/// vector and scalar paths must give the same words there. Run the tests once more with
/// DOTNET_EnableAVX2=0 (128-bit vectors) and with DOTNET_EnableHWIntrinsic=0 (scalar only).
/// </summary>
public class RopGeneralShiftTests
{
    // Widths in words that are not a multiple of either vector size, with enough full words
    // for both vector loops to run, plus one partial word.
    private static readonly int[] WidthsInBits = { 33, 9 * 32 + 5, 13 * 32 + 1, 21 * 32 + 31, 37 * 32 + 17 };

    private static readonly int[] SourceOps =
    {
        L.PIX_SRC, L.PIX_NOT(L.PIX_SRC),
        L.PIX_SRC | L.PIX_DST, L.PIX_SRC & L.PIX_DST, L.PIX_SRC ^ L.PIX_DST,
        L.PIX_NOT(L.PIX_SRC) | L.PIX_DST, L.PIX_NOT(L.PIX_SRC) & L.PIX_DST,
        L.PIX_SRC | L.PIX_NOT(L.PIX_DST), L.PIX_SRC & L.PIX_NOT(L.PIX_DST),
        L.PIX_NOT(L.PIX_SRC | L.PIX_DST), L.PIX_NOT(L.PIX_SRC & L.PIX_DST),
        L.PIX_NOT(L.PIX_SRC ^ L.PIX_DST),
    };

    private static readonly MethodInfo GeneralLow =
        typeof(Pix).GetMethod("rasteropGeneralLow", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("rasteropGeneralLow not found");

    [Fact]
    public void GeneralLowWithAShiftOfZeroMatchesTheReference()
    {
        var rng = new Random(730215);
        foreach (int width in WidthsInBits) {
            foreach (int op in SourceOps) {
                foreach (int dx in new[] { 0, 32 }) {
                    foreach (int sx in new[] { 0, 64 }) {
                        int imageWidth = width + 96;
                        Pix expected = NaiveRop.RandomPix(rng, imageWidth, 5, 1);
                        Pix actual = Pix.Copy(null, expected);
                        Pix src = NaiveRop.RandomPix(rng, imageWidth, 5, 1);
                        NaiveRop.Rasterop(expected, dx, 1, width, 3, op, src, sx, 2);
                        GeneralLow.Invoke(null, new object[]
                        {
                            actual.Data, actual.Wpl, dx, 1, width, 3, op, src.Data, src.Wpl, sx, 2,
                        });
                        Assert.True(expected.Data.AsSpan().SequenceEqual(actual.Data),
                                    $"width {width}, op {op}, dx {dx}, sx {sx}");
                    }
                }
            }
        }
    }
}
