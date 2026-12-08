using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Leptonica;
using Xunit;

namespace Leptonica.Managed.Tests.Gpu;

[Collection("GpuSequential")]
public sealed class CpuOnlyScopeTests
{
    private static int ProbeState()
    {
        FieldInfo f = typeof(LeptGpu).GetField("s_hwProbeState", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (int)f.GetValue(null)!;
    }

    [Fact]
    public void InsideTheScopeModeIsCpuOnly_AndTheGlobalModeIsNotChanged()
    {
        GpuMode original = LeptGpu.Mode;
        try
        {
            LeptGpu.Mode = GpuMode.Auto;
            using (LeptGpu.CpuOnlyScope())
            {
                Assert.Equal(GpuMode.CpuOnly, LeptGpu.Mode);
                Assert.False(LeptGpu.ShouldOffload(pixelCount: 4000L * 4000, opsPerPixel: 100));
                Assert.Null(LeptGpu.ActiveDeviceName);
            }
            Assert.Equal(GpuMode.Auto, LeptGpu.Mode);

            LeptGpu.Mode = GpuMode.ForceGpu;
            using (LeptGpu.CpuOnlyScope())
            {
                Assert.Equal(GpuMode.CpuOnly, LeptGpu.Mode);
                Assert.False(LeptGpu.ShouldOffload(pixelCount: 1, opsPerPixel: 1));
            }
            Assert.Equal(GpuMode.ForceGpu, LeptGpu.Mode);
        }
        finally
        {
            LeptGpu.Mode = original;
        }
    }

    [Fact]
    public void TheScopeDoesNotProbeForAGpu()
    {
        GpuMode original = LeptGpu.Mode;
        try
        {
            LeptGpu.Mode = GpuMode.Auto;
            LeptGpu.Shutdown(); // forget an earlier probe
            Assert.Equal(0, ProbeState());
            using (LeptGpu.CpuOnlyScope())
            {
                Assert.False(LeptGpu.ShouldOffload(pixelCount: 4000L * 4000, opsPerPixel: 100));
                Assert.False(LeptGpu.Warmup());
                Assert.False(LeptGpu.IsHardwareGpuAvailable);
                Pix pix = Pix.Create(1200, 1200, 8);
                _ = pix.ScaleLI(0.9f, 0.9f);
            }
            Assert.Equal(0, ProbeState());
        }
        finally
        {
            LeptGpu.Mode = original;
        }
    }

    [Fact]
    public void ScopesNest_AndRestoreThePreviousState()
    {
        GpuMode original = LeptGpu.Mode;
        try
        {
            LeptGpu.Mode = GpuMode.Auto;
            using (LeptGpu.BeginScope(null, GpuMode.ForceGpu))
            {
                Assert.Equal(GpuMode.ForceGpu, LeptGpu.Mode);
                using (LeptGpu.CpuOnlyScope())
                {
                    Assert.Equal(GpuMode.CpuOnly, LeptGpu.Mode);
                    using (LeptGpu.CpuOnlyScope())
                        Assert.Equal(GpuMode.CpuOnly, LeptGpu.Mode);
                    Assert.Equal(GpuMode.CpuOnly, LeptGpu.Mode);
                }
                Assert.Equal(GpuMode.ForceGpu, LeptGpu.Mode);
            }
            Assert.Equal(GpuMode.Auto, LeptGpu.Mode);
        }
        finally
        {
            LeptGpu.Mode = original;
        }
    }

    [Fact]
    public void DisposingTwiceIsHarmless()
    {
        GpuMode original = LeptGpu.Mode;
        try
        {
            LeptGpu.Mode = GpuMode.Auto;
            IDisposable outer = LeptGpu.CpuOnlyScope();
            IDisposable inner = LeptGpu.CpuOnlyScope();
            inner.Dispose();
            inner.Dispose();
            Assert.Equal(GpuMode.CpuOnly, LeptGpu.Mode);
            outer.Dispose();
            outer.Dispose();
            Assert.Equal(GpuMode.Auto, LeptGpu.Mode);
        }
        finally
        {
            LeptGpu.Mode = original;
        }
    }

    [Fact]
    public void AnotherThreadIsNotAffected_ButTheChildrenOfTheFlowAre()
    {
        GpuMode original = LeptGpu.Mode;
        try
        {
            LeptGpu.Mode = GpuMode.Auto;
            using var scopeEntered = new ManualResetEventSlim();
            using var observed = new ManualResetEventSlim();
            GpuMode seenByOtherThread = GpuMode.CpuOnly;
            // The thread starts before the scope, so it does not inherit it.
            var other = new Thread(() =>
            {
                scopeEntered.Wait();
                seenByOtherThread = LeptGpu.Mode;
                observed.Set();
            });
            other.Start();

            using (LeptGpu.CpuOnlyScope())
            {
                scopeEntered.Set();
                observed.Wait();
                GpuMode seenByChild = GpuMode.Auto;
                var child = new Thread(() => seenByChild = LeptGpu.Mode);
                child.Start();
                child.Join();
                Assert.Equal(GpuMode.CpuOnly, seenByChild);
            }
            other.Join();
            Assert.Equal(GpuMode.Auto, seenByOtherThread);
        }
        finally
        {
            LeptGpu.Mode = original;
        }
    }

    [Fact]
    public async Task TheScopeSurvivesAwait_AndConcurrentFlowsAreIsolated()
    {
        GpuMode original = LeptGpu.Mode;
        try
        {
            LeptGpu.Mode = GpuMode.ForceGpu;
            Task[] flows = new Task[16];
            for (int i = 0; i < flows.Length; i++)
            {
                bool scoped = i % 2 == 0;
                flows[i] = Task.Run(async () =>
                {
                    for (int round = 0; round < 50; round++)
                    {
                        if (scoped)
                        {
                            using (LeptGpu.CpuOnlyScope())
                            {
                                await Task.Yield();
                                Assert.Equal(GpuMode.CpuOnly, LeptGpu.Mode);
                                await Task.Delay(1);
                                Assert.Equal(GpuMode.CpuOnly, LeptGpu.Mode);
                            }
                        }
                        else
                        {
                            await Task.Yield();
                            Assert.Equal(GpuMode.ForceGpu, LeptGpu.Mode);
                        }
                    }
                });
            }
            await Task.WhenAll(flows);
            Assert.Equal(GpuMode.ForceGpu, LeptGpu.Mode);
        }
        finally
        {
            LeptGpu.Mode = original;
        }
    }

    [Fact]
    public void ResultsInsideTheScopeEqualTheResultsOutside()
    {
        Pix pix = Pix.Create(300, 200, 8);
        for (int y = 0; y < 200; y++)
            for (int x = 0; x < 300; x++)
                pix.SetPixel(x, y, (uint)((x * 7 + y * 13) & 255));

        Pix outside = pix.ScaleLI(1.5f, 1.5f);
        Pix inside;
        using (LeptGpu.CpuOnlyScope())
            inside = pix.ScaleLI(1.5f, 1.5f);
        Assert.True(Pix.Equal(outside, inside));
    }
}
