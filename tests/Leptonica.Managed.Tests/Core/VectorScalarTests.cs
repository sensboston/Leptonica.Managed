using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit.Abstractions;

namespace Leptonica.Managed.Tests.Core;

/// <summary>
/// The vector paths give the same results as the scalar ones: runs the bounds audit tool in its simd mode, which reads
/// every case once as the machine runs it and once with the hardware intrinsics off, on a subset of its sizes.
/// </summary>
public class VectorScalarTests
{
    /// <summary>Widths of the subset: every third one up to 130, so that each vector width has its remainders.</summary>
    private const string Widths = "1-130/3";

    /// <summary>Heights of the subset: odd ones, as the tool's own default.</summary>
    private const string Heights = "1,3,9";

    /// <summary>The longest the run may take before the test fails.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

    private readonly ITestOutputHelper _output;

    /// <summary>Makes the test with the output of xUnit.</summary>
    public VectorScalarTests(ITestOutputHelper output) => _output = output;

    /// <summary>No case differs between the two runs, and no raster is written past its end in either.</summary>
    [Fact]
    public async Task VectorPaths_MatchScalarPaths()
    {
        string tool = ToolPath();
        Assert.True(File.Exists(tool), $"the bounds audit tool is not built at {tool}");
        var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string a in new[] { tool, "--mode", "simd", "--processes", Math.Min(Environment.ProcessorCount, 4).ToString(),
                                     "--widths", Widths, "--heights", Heights })
            psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi)!;
        using var timeout = new CancellationTokenSource(Limit);
        Task<string> errorsRead = p.StandardError.ReadToEndAsync(timeout.Token);
        string output = await p.StandardOutput.ReadToEndAsync(timeout.Token);
        string errors = await errorsRead;
        await p.WaitForExitAsync(timeout.Token);
        _output.WriteLine(output);
        _output.WriteLine(errors);
        Assert.True(p.ExitCode == 0, string.Join("\n", output.Split('\n').TakeLast(60)) + errors);
    }

    /// <summary>The tool's assembly, built in the configuration of this test assembly.</summary>
    private static string ToolPath()
    {
        // The test assembly is in tests/Leptonica.Managed.Tests/bin/<configuration>/<framework>.
        var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string framework = here.Name, configuration = here.Parent!.Name;
        DirectoryInfo? root = here;
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "tools", "RasterGuard")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "tools", "RasterGuard", "bin", configuration, framework, "RasterGuard.dll");
    }
}
