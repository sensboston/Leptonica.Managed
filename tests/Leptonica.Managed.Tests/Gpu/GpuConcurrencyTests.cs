using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Leptonica;
using Leptonica.Gpu;
using Xunit;

namespace Leptonica.Managed.Tests.Gpu;

/// <summary>
/// Many threads share one accelerator, as an application does when it processes pages in parallel. Every
/// use of the accelerator and its buffer pool must be serialized; a result that differs from the
/// single-threaded one, an exception or a crash of the process shows a race. The hardware cases return early
/// on a machine without a CUDA or OpenCL device; the ILGPU CPU accelerator runs everywhere.
/// </summary>
[Collection("GpuSequential")]
public sealed class GpuConcurrencyTests
{
    // Enough threads to keep several operations waiting for the accelerator at any time.
    private const int ThreadCount = 16;

    private delegate bool GpuOperation(IlGpuAccelerator gpu, out Pix? result);

    private sealed record Case(string Name, GpuOperation Run, Pix Expected);

    private static IlGpuAccelerator? CreateAccelerator(bool hardware) =>
        hardware
            ? IlGpuAccelerator.TryCreateHardwareOnly()
            : IlGpuAccelerator.Create(GpuBackendPreference.Cpu);

    private static Pix MakeGray(int w, int h, int seed)
    {
        var rng = new Random(seed);
        Pix pix = Pix.Create(w, h, 8);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                pix.SetPixel(x, y, (uint)(((x * 7 + y * 13) ^ rng.Next(0, 64)) & 0xFF));
        return pix;
    }

    private static Pix MakeRgb(int w, int h, int seed)
    {
        var rng = new Random(seed);
        Pix pix = Pix.Create(w, h, 32);
        for (int y = 0; y < h; y++) {
            for (int x = 0; x < w; x++) {
                Pix.ComposeRGBPixel(
                    (x * 5 + y * 3 + rng.Next(0, 32)) & 0xFF,
                    (x * 11 + y * 7 + rng.Next(0, 32)) & 0xFF,
                    (x * 3 + y * 17 + rng.Next(0, 32)) & 0xFF,
                    out uint pixel);
                pix.SetPixel(x, y, pixel);
            }
        }
        return pix;
    }

    // Sizes are chosen so that the device buffers fall into different pool buckets: below the smallest
    // bucket, a middle bucket, and (on hardware only, the CPU accelerator is too slow) a large one.
    private static List<Case> MakeCases(IlGpuAccelerator gpu, bool hardware)
    {
        var sizes = new List<(int W, int H)> { (64, 48), (300, 200) };
        if (hardware)
            sizes.Add((1200, 900));

        L_Kernel gauss = L_Kernel.MakeGaussianKernel(2, 2, 1.4f, 1.0f);
        var operations = new List<(string Name, Func<Pix, GpuOperation> Make, bool Rgb)> {
            ("median 5x5", src => (IlGpuAccelerator g, out Pix? r) => g.TryRankFilterGray(src, 5, 5, 0.5f, out r), false),
            ("dilate 5x3", src => (IlGpuAccelerator g, out Pix? r) => g.TryMorphGrayBrick(src, 5, 3, true, out r), false),
            ("open 3x5", src => (IlGpuAccelerator g, out Pix? r) => g.TryOpenCloseGrayBrick(src, 3, 5, true, out r), false),
            ("convolve", src => (IlGpuAccelerator g, out Pix? r) => g.TryConvolve(src, gauss, 8, 1, 1, 1, out r), false),
            ("color close", src => (IlGpuAccelerator g, out Pix? r) => g.TryColorMorph(src, L.L_MORPH_CLOSE, 3, 3, out r), true),
        };

        var cases = new List<Case>();
        int seed = 1;
        foreach ((int w, int h) in sizes) {
            foreach ((string name, Func<Pix, GpuOperation> make, bool rgb) in operations) {
                Pix src = rgb ? MakeRgb(w, h, seed) : MakeGray(w, h, seed);
                seed++;
                GpuOperation run = make(src);
                // The reference is the single-threaded result of the same accelerator. An operation the
                // backend declines (floating point kernels on OpenCL) is left out.
                if (run(gpu, out Pix? expected) && expected != null)
                    cases.Add(new Case($"{name} {w}x{h}", run, expected));
            }
        }
        return cases;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManyThreadsShareOneAccelerator_AndGetTheSingleThreadedResults(bool hardware)
    {
        using IlGpuAccelerator? created = CreateAccelerator(hardware);
        if (created == null)
            return; // no hardware GPU on this machine
        IlGpuAccelerator gpu = created;

        List<Case> cases = MakeCases(gpu, hardware);
        Assert.NotEmpty(cases);
        int rounds = hardware ? 40 : 4;
        var failures = new ConcurrentQueue<string>();
        using var start = new Barrier(ThreadCount);

        var threads = new Thread[ThreadCount];
        for (int t = 0; t < ThreadCount; t++) {
            int threadIndex = t;
            threads[t] = new Thread(() => {
                start.SignalAndWait();
                for (int round = 0; round < rounds; round++) {
                    // Each thread walks the cases in its own order, so different sizes and kernels overlap.
                    for (int i = 0; i < cases.Count; i++) {
                        Case c = cases[(i + threadIndex + round) % cases.Count];
                        try {
                            if (!c.Run(gpu, out Pix? result) || result == null)
                                failures.Enqueue($"{c.Name}: the accelerator declined the operation");
                            else if (!Pix.Equal(c.Expected, result))
                                failures.Enqueue($"{c.Name}: the result differs from the single-threaded one");
                        } catch (Exception ex) {
                            failures.Enqueue($"{c.Name}: {ex.GetType().Name}: {ex.Message}");
                        }
                    }
                }
            });
            threads[t].Start();
        }
        foreach (Thread thread in threads)
            thread.Join();

        Assert.True(failures.IsEmpty, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposingWhileOtherThreadsRun_EndsInCpuFallbackWithoutErrors(bool hardware)
    {
        IlGpuAccelerator? created = CreateAccelerator(hardware);
        if (created == null)
            return; // no hardware GPU on this machine
        IlGpuAccelerator gpu = created;

        List<Case> cases;
        try {
            cases = MakeCases(gpu, hardware);
        } catch {
            gpu.Dispose();
            throw;
        }
        var failures = new ConcurrentQueue<string>();
        int successes = 0;
        bool stop = false;

        var threads = new Thread[ThreadCount];
        for (int t = 0; t < ThreadCount; t++) {
            int threadIndex = t;
            threads[t] = new Thread(() => {
                for (int i = threadIndex; !Volatile.Read(ref stop); i++) {
                    Case c = cases[i % cases.Count];
                    try {
                        // After the disposal the operation is declined (the caller then runs it on the
                        // CPU); before it the result must be correct.
                        if (c.Run(gpu, out Pix? result) && result != null) {
                            if (!Pix.Equal(c.Expected, result))
                                failures.Enqueue($"{c.Name}: the result differs from the single-threaded one");
                            Interlocked.Increment(ref successes);
                        }
                    } catch (Exception ex) {
                        failures.Enqueue($"{c.Name}: {ex.GetType().Name}: {ex.Message}");
                    }
                }
            });
            threads[t].Start();
        }

        SpinWait.SpinUntil(() => Volatile.Read(ref successes) >= ThreadCount, TimeSpan.FromSeconds(60));
        gpu.Dispose();
        gpu.Dispose();
        Thread.Sleep(100); // let the threads run against the disposed accelerator for a while
        Volatile.Write(ref stop, true);
        foreach (Thread thread in threads)
            thread.Join();

        Assert.True(failures.IsEmpty, string.Join(Environment.NewLine, failures));
        Assert.True(successes > 0);
        Assert.False(cases[0].Run(gpu, out Pix? afterDispose));
        Assert.Null(afterDispose);
    }

    [Fact]
    public void ParallelOperationsThroughTheGlobalPath_SurviveRepeatedShutdown()
    {
        // ForceGpu uses the hardware GPU when there is one and the ILGPU CPU accelerator otherwise, so this
        // runs on every machine. A second thread keeps shutting the accelerators down, as configuration
        // changes and the exit handler do, while the others use them.
        GpuMode original = LeptGpu.Mode;
        Pix src = MakeGray(320, 240, 7);
        Pix expected;
        using (LeptGpu.CpuOnlyScope())
            expected = src.RankFilterGray(5, 5, 0.5f);

        var failures = new ConcurrentQueue<string>();
        try {
            LeptGpu.Mode = GpuMode.ForceGpu;
            LeptGpu.ResetDispatchCount();
            bool stop = false;
            var workers = new Thread[ThreadCount];
            for (int t = 0; t < ThreadCount; t++) {
                workers[t] = new Thread(() => {
                    for (int i = 0; i < 6; i++) {
                        try {
                            if (!Pix.Equal(expected, src.RankFilterGray(5, 5, 0.5f)))
                                failures.Enqueue("the result differs from the CPU result");
                        } catch (Exception ex) {
                            failures.Enqueue($"{ex.GetType().Name}: {ex.Message}");
                        }
                    }
                });
                workers[t].Start();
            }
            var shutdown = new Thread(() => {
                while (!Volatile.Read(ref stop)) {
                    LeptGpu.Shutdown();
                    Thread.Sleep(20);
                }
            });
            shutdown.Start();

            foreach (Thread worker in workers)
                worker.Join();
            Volatile.Write(ref stop, true);
            shutdown.Join();

            Assert.True(failures.IsEmpty, string.Join(Environment.NewLine, failures));
            Assert.True(LeptGpu.DispatchCount > 0, "no operation ran on the accelerator");
        } finally {
            LeptGpu.Mode = original;
            LeptGpu.Shutdown();
        }
    }
}
