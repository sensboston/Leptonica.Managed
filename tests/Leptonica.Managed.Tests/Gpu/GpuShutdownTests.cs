using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Leptonica;
using Leptonica.Gpu;
using Xunit;

namespace Leptonica.Managed.Tests.Gpu;

/// <summary>
/// <see cref="LeptGpu.Shutdown"/> runs from exit handlers, possibly for several copies of the library and
/// in any state, so it must never throw; and a copy loaded into a collectible
/// <see cref="AssemblyLoadContext"/> must not be kept alive by its exit handler.
/// </summary>
[Collection("GpuSequential")]
public sealed class GpuShutdownTests
{
    private static FieldInfo StaticField(string name) =>
        typeof(LeptGpu).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingFieldException(nameof(LeptGpu), name);

    [Fact]
    public void ShutdownTwice_IsHarmless_AndTheGpuPathWorksAgainAfterIt()
    {
        GpuMode original = LeptGpu.Mode;
        try {
            LeptGpu.Mode = GpuMode.ForceGpu;
            Assert.True(LeptGpu.Warmup());
            LeptGpu.Shutdown();
            LeptGpu.Shutdown();
            Assert.Null(StaticField("s_autoHwAccelerator").GetValue(null));
            Assert.Null(StaticField("s_forceCpuFallbackAccelerator").GetValue(null));
            Assert.True(LeptGpu.Warmup());
        } finally {
            LeptGpu.Mode = original;
            LeptGpu.Shutdown();
        }
    }

    [Fact]
    public void ShutdownAfterATornState_DoesNotThrow_AndOperationsFallBackToTheCpu()
    {
        // The state an earlier, interrupted shutdown or another owner can leave behind: the probe says a
        // GPU is ready, but the accelerators it names are already disposed.
        GpuMode original = LeptGpu.Mode;
        IlGpuAccelerator disposedHw = IlGpuAccelerator.Create(GpuBackendPreference.Cpu);
        IlGpuAccelerator disposedCpu = IlGpuAccelerator.Create(GpuBackendPreference.Cpu);
        disposedHw.Dispose();
        disposedCpu.Dispose();

        Pix src = Pix.Create(300, 200, 8);
        for (int y = 0; y < src.Height; y++)
            for (int x = 0; x < src.Width; x++)
                src.SetPixel(x, y, (uint)((x * 7 + y * 13) & 0xFF));
        Pix expected;
        using (LeptGpu.CpuOnlyScope())
            expected = src.RankFilterGray(5, 5, 0.5f);

        try {
            LeptGpu.Shutdown();
            StaticField("s_autoHwAccelerator").SetValue(null, disposedHw);
            StaticField("s_forceCpuFallbackAccelerator").SetValue(null, disposedCpu);
            StaticField("s_hwProbeState").SetValue(null, 1);

            LeptGpu.Mode = GpuMode.ForceGpu;
            Assert.True(Pix.Equal(expected, src.RankFilterGray(5, 5, 0.5f)));

            LeptGpu.Shutdown();
            LeptGpu.Shutdown();
            Assert.Equal(0, (int)StaticField("s_hwProbeState").GetValue(null)!);
            Assert.Null(StaticField("s_autoHwAccelerator").GetValue(null));
            Assert.Null(StaticField("s_forceCpuFallbackAccelerator").GetValue(null));
        } finally {
            LeptGpu.Mode = original;
            LeptGpu.Shutdown();
        }
    }

    [Fact]
    public void AfterTheExitHandler_NoAcceleratorIsCreated_EvenInForceGpu()
    {
        // The flag the exit handler sets; it is cleared again so that the other tests can use the GPU.
        GpuMode original = LeptGpu.Mode;
        FieldInfo exiting = StaticField("s_exiting");
        try {
            LeptGpu.Shutdown();
            exiting.SetValue(null, true);
            LeptGpu.Mode = GpuMode.ForceGpu;
            Assert.False(LeptGpu.Warmup());
            Assert.False(LeptGpu.ShouldOffload(pixelCount: 1, opsPerPixel: 1));
            Assert.Null(LeptGpu.ActiveDeviceName);
            Assert.Null(StaticField("s_autoHwAccelerator").GetValue(null));
            Assert.Null(StaticField("s_forceCpuFallbackAccelerator").GetValue(null));
        } finally {
            exiting.SetValue(null, false);
            LeptGpu.Mode = original;
            LeptGpu.Shutdown();
        }
    }

    /// <summary>Loads the library and ILGPU from the test output folder, as a plugin host does.</summary>
    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        public PluginLoadContext() : base("Leptonica.Managed unload test", isCollectible: true) { }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            string? name = assemblyName.Name;
            if (name == null)
                return null;
            bool own = name == "Leptonica.Managed" || name == "Leptonica.Managed.Tests" || name.StartsWith("ILGPU", StringComparison.Ordinal);
            string path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
            return own && File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }

    // Kept out of line so that no reference to the context or its types stays on the test's stack.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference UseTheGpuPathInACollectibleContext(out string report)
    {
        var context = new PluginLoadContext();
        Assembly tests = context.LoadFromAssemblyPath(typeof(GpuShutdownTests).Assembly.Location);
        Type probe = tests.GetType(typeof(UnloadProbe).FullName!, throwOnError: true)!;
        Assert.NotSame(typeof(UnloadProbe), probe);
        report = (string)probe.GetMethod(nameof(UnloadProbe.Run))!.Invoke(null, null)!;
        context.Unload();
        return new WeakReference(context);
    }

    [Fact]
    public void ACopyLoadedIntoACollectibleContext_UsesTheGpuPath_AndIsCollectedAfterUnload()
    {
        WeakReference context = UseTheGpuPathInACollectibleContext(out string report);
        Assert.StartsWith("dispatches=", report);
        Assert.DoesNotContain("dispatches=0", report);

        // Collection of a context takes a few collections: the loader allocator is released in steps.
        for (int i = 0; context.IsAlive && i < 100; i++) {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(context.IsAlive, $"the context was not collected ({report})");
    }
}

/// <summary>
/// Runs inside the collectible context of
/// <see cref="GpuShutdownTests.ACopyLoadedIntoACollectibleContext_UsesTheGpuPath_AndIsCollectedAfterUnload"/>,
/// against that context's own copy of the library. It must not touch xunit.
/// </summary>
internal static class UnloadProbe
{
    /// <summary>Runs one operation on the accelerator and reports how many operations it dispatched.</summary>
    public static string Run()
    {
        // ForceGpu takes the hardware GPU when there is one and the ILGPU CPU accelerator otherwise.
        LeptGpu.Mode = GpuMode.ForceGpu;
        Pix src = Pix.Create(128, 96, 8);
        for (int y = 0; y < src.Height; y++)
            for (int x = 0; x < src.Width; x++)
                src.SetPixel(x, y, (uint)((x * 5 + y * 3) & 0xFF));
        _ = src.RankFilterGray(5, 5, 0.5f);
        return $"dispatches={LeptGpu.DispatchCount}, device={LeptGpu.ActiveDeviceName}";
    }
}
