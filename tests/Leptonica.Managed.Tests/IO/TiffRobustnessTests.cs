using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Leptonica;
using Leptonica.Managed.Tests.Reg;
using Xunit;

namespace Leptonica.Managed.Tests.IOTests;

/// <summary>
/// Malformed TIFF input must end in a documented failure (null result or a C error path exception)
/// and must not allocate or loop on untrusted sizes.
/// </summary>
[Collection("LeptDebugOK")]
public class TiffRobustnessTests
{
    private static string RegressionDir => Path.Combine(AppContext.BaseDirectory, "IO", "TiffRegressions");

    public static IEnumerable<object[]> RegressionFiles()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "IO", "TiffRegressions");
        foreach (string f in Directory.GetFiles(dir, "*.tif"))
            yield return new object[] { Path.GetFileName(f) };
    }

    /// <summary>Calls every in-memory TIFF reader; only a null result or a C error path may come out.</summary>
    internal static void Probe(byte[] data)
    {
        if (data.Length == 0)
            return;
        Pix? Safe(Func<Pix?> call) => LeptCompat.CallOrNull(call);
        _ = Safe(() => Pix.ReadMemTiff(data, 0));
        _ = Safe(() => Pix.ReadMemTiff(data, 1));
        _ = Safe(() => Pix.ReadMem(data));
        long offset = 0;
        _ = Safe(() => Pix.ReadMemFromMultipageTiff(data, ref offset));
        LeptCompat.CallOrError(() => Pix.ReadHeaderMemTiff(data, 0, out _, out _, out _, out _, out _, out _, out _));
        LeptCompat.CallOrError(() => Pix.ReadHeaderMem(data, out _, out _, out _, out _, out _, out _));
        try
        {
            _ = Pixa.ReadMemMultipageTiff(data);
        }
        catch (Exception e) when (LeptCompat.IsCError(e)) { }
        using var ms = new MemoryStream(data);
        _ = Safe(() => Pix.ReadStreamTiff(ms, 0));
        _ = Safe(() => Pix.ReadStream(ms, 0));
        LeptCompat.CallOrError(() => Pix.TiffGetCount(ms, out _));
        LeptCompat.CallOrError(() => Pix.GetTiffResolution(ms, out _, out _));
        LeptCompat.CallOrError(() => Pix.FindTiffCompression(ms, out _));
        LeptCompat.CallOrError(() => Pix.FreadHeaderTiff(ms, 0, out _, out _, out _, out _, out _, out _, out _));
    }

    [Theory]
    [MemberData(nameof(RegressionFiles))]
    public void RegressionInputGivesADocumentedFailureQuickly(string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(RegressionDir, name));
        Probe(data); // warm up the JIT
        var sw = Stopwatch.StartNew();
        Probe(data);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 100, $"{name}: {sw.ElapsedMilliseconds} ms");
    }

    private static void ProbeQuick(byte[] data)
    {
        if (data.Length == 0)
            return;
        _ = LeptCompat.CallOrNull(() => Pix.ReadMemTiff(data, 0));
        _ = LeptCompat.CallOrNull(() => Pix.ReadMemTiff(data, 1));
        LeptCompat.CallOrError(() => Pix.ReadHeaderMemTiff(data, 0, out _, out _, out _, out _, out _, out _, out _));
        try
        {
            _ = Pixa.ReadMemMultipageTiff(data);
        }
        catch (Exception e) when (LeptCompat.IsCError(e)) { }
    }

    [Fact]
    public void MutatedTiffFilesGiveOnlyDocumentedFailures()
    {
        if (!Directory.Exists(TestPaths.ProgDir))
            return; // testdata/prog is not available
        var files = new List<string>();
        foreach (string f in Directory.GetFiles(TestPaths.ProgDir, "*.tif", SearchOption.AllDirectories))
        {
            if (new FileInfo(f).Length <= 40000)
                files.Add(f);
        }
        files.Sort(StringComparer.Ordinal);
        Assert.NotEmpty(files);

        var sw = Stopwatch.StartNew();
        List<string> failures = MutationFuzz.Run(files, iterations: 250, seed: 20260101,
            ProbeQuick, maxMillisPerInput: 2000, maxAllocatedBytes: 400L << 20);
        sw.Stop();
        Assert.True(failures.Count == 0, MutationFuzz.Describe(failures));
        Assert.True(sw.Elapsed.TotalSeconds < 60, $"fuzz run took {sw.Elapsed.TotalSeconds:F1} s");
    }
}
