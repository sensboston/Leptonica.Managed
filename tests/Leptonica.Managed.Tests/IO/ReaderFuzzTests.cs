using System;
using System.Collections.Generic;
using System.IO;
using Leptonica;
using Leptonica.Managed.Tests.Reg;
using Xunit;

namespace Leptonica.Managed.Tests.IOTests;

/// <summary>
/// Mutation fuzzing of the in-memory readers of the other image formats. The seeds are small
/// images written by the library; the readers must give null or a C error path exception only.
/// </summary>
[Collection("LeptDebugOK")]
public class ReaderFuzzTests
{
    private static Pix MakeImage(int w, int h, int depth)
    {
        Pix pix = Pix.Create(w, h, depth);
        var rng = new Random(7);
        int maxval = depth == 32 ? 255 : (1 << depth) - 1;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (depth == 32)
                {
                    pix.SetRGBPixel(x, y, (x * 8) & 255, (y * 10) & 255, rng.Next(256));
                }
                else
                {
                    int v = ((x / 3 + y / 2) % 2 == 0) ? maxval : rng.Next(maxval + 1);
                    pix.SetPixel(x, y, (uint)v);
                }
            }
        }
        return pix;
    }

    // WebP and JPEG 2000 are left out: a mutated header can ask for an image of up to 16383 x 16383
    // (WebP) or 2^31 (JPEG 2000) pixels and the decoders allocate it (seconds and GBs on one input).
    public static IEnumerable<object[]> Formats()
    {
        yield return new object[] { "png", L.IFF_PNG };
        yield return new object[] { "jpeg", L.IFF_JFIF_JPEG };
        yield return new object[] { "bmp", L.IFF_BMP };
        yield return new object[] { "pnm", L.IFF_PNM };
        yield return new object[] { "gif", L.IFF_GIF };
        yield return new object[] { "spix", L.IFF_SPIX };
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void MutatedFilesGiveOnlyDocumentedFailures(string name, int format)
    {
        string dir = Path.Combine(Path.GetTempPath(), "lept_fuzz_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            int n = 0;
            foreach (int depth in new[] { 1, 8, 32 })
            {
                byte[] bytes;
                try
                {
                    bytes = Pix.WriteMem(MakeImage(40, 30, depth), format);
                }
                catch (Exception e) when (LeptCompat.IsCError(e) || e is NotSupportedException)
                {
                    continue;
                }
                File.WriteAllBytes(Path.Combine(dir, $"seed{n++}-{depth}"), bytes);
            }
            Assert.True(n > 0, "no seed written for " + name);

            List<string> failures = MutationFuzz.Run(Directory.GetFiles(dir), iterations: IterationsFor(name),
                seed: 12345,
                data =>
                {
                    if (data.Length >= 12)
                        _ = Pix.ReadMem(data);
                },
                maxMillisPerInput: 3000, maxAllocatedBytes: 600L << 20);
            Assert.True(failures.Count == 0, MutationFuzz.Describe(failures));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static int IterationsFor(string name) => 300;
}
