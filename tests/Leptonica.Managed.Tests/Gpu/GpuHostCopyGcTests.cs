using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using Leptonica;
using Leptonica.Gpu;
using Xunit;

namespace Leptonica.Managed.Tests.Gpu;

/// <summary>
/// Host copies run while another thread keeps forcing compacting collections. The managed arrays of small
/// images live on the small object heap and are moved by such a collection, so an array that is not pinned
/// until the driver has finished with it (OpenCL copies in ILGPU are not blocking) gives wrong pixels or
/// corrupts the heap. Backends that the machine does not have are left out by returning early.
/// </summary>
[Collection("GpuSequential")]
public sealed class GpuHostCopyGcTests
{
    private const int ThreadCount = 8;
    private const int ImagesPerThread = 150;

    // Bounds the run time on a slow backend: the collections stop the world very often.
    private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(45);

    private static IlGpuAccelerator? TryCreate(GpuBackendPreference backend)
    {
        try {
            return IlGpuAccelerator.Create(backend);
        } catch (InvalidOperationException) {
            return null; // no device of this kind
        }
    }

    private static Pix MakeGray(Random rng)
    {
        Pix pix = Pix.Create(rng.Next(24, 200), rng.Next(16, 120), 8);
        uint[] data = pix.Data;
        for (int i = 0; i < data.Length; i++)
            data[i] = (uint)rng.Next();
        pix.SetPadBits(0);
        return pix;
    }

    [Theory]
    [InlineData("OpenCL")]
    [InlineData("Cuda")]
    [InlineData("Cpu")]
    public void CopiesOfSmallImages_SurviveCompactingCollections(string backendName)
    {
        GpuBackendPreference backend = Enum.Parse<GpuBackendPreference>(backendName);
        using IlGpuAccelerator? created = TryCreate(backend);
        if (created == null)
            return;
        IlGpuAccelerator gpu = created;
        int images = backend == GpuBackendPreference.Cpu ? ImagesPerThread / 5 : ImagesPerThread;

        var failures = new ConcurrentQueue<string>();
        bool stop = false;
        // Generation 0 collections are enough: the arrays of the images were just allocated there, and a
        // compacting gen 0 collection moves every survivor. A short pause keeps the workers running.
        var collector = new Thread(() => {
            while (!Volatile.Read(ref stop)) {
                GC.Collect(0, GCCollectionMode.Forced, blocking: true, compacting: true);
                Thread.Sleep(1);
            }
        });
        collector.Start();

        int checkedImages = 0;
        Stopwatch clock = Stopwatch.StartNew();
        var workers = new Thread[ThreadCount];
        for (int t = 0; t < ThreadCount; t++) {
            int seed = 1000 + t;
            workers[t] = new Thread(() => {
                var rng = new Random(seed);
                for (int i = 0; i < images && clock.Elapsed < TimeLimit; i++) {
                    // Garbage between the images, so that a collection has objects to move them past.
                    _ = new byte[rng.Next(64, 4096)];
                    Pix src = MakeGray(rng);
                    _ = new byte[rng.Next(64, 4096)];
                    try {
                        CheckRoundTrip(gpu, src, failures);
                        CheckOperations(gpu, src, failures);
                        Interlocked.Increment(ref checkedImages);
                    } catch (Exception ex) {
                        failures.Enqueue($"{src.Width}x{src.Height}: {ex.GetType().Name}: {ex.Message}");
                    }
                }
            });
            workers[t].Start();
        }
        foreach (Thread worker in workers)
            worker.Join();
        Volatile.Write(ref stop, true);
        collector.Join();

        Assert.True(checkedImages > 0, "no image was checked");
        Assert.True(failures.IsEmpty, $"{gpu.BackendKind} ({gpu.DeviceName}):{Environment.NewLine}" + string.Join(Environment.NewLine, failures));
    }

    private static void CheckRoundTrip(IlGpuAccelerator gpu, Pix src, ConcurrentQueue<string> failures)
    {
        using GpuPix device = gpu.Upload(src);
        Pix back = device.Download();
        if (!Pix.Equal(src, back))
            failures.Enqueue($"{src.Width}x{src.Height}: upload and download changed the pixels");
    }

    // Integer kernels only: they run on every backend, OpenCL included, and are bit exact with the CPU.
    private static void CheckOperations(IlGpuAccelerator gpu, Pix src, ConcurrentQueue<string> failures)
    {
        Pix expectedRank, expectedDilate;
        using (LeptGpu.CpuOnlyScope()) {
            expectedRank = src.RankFilterGray(3, 3, 0.5f);
            expectedDilate = src.DilateGray(3, 3);
        }
        if (!gpu.TryRankFilterGray(src, 3, 3, 0.5f, out Pix? rank))
            failures.Enqueue($"{src.Width}x{src.Height}: the rank filter was declined");
        else if (!Pix.Equal(expectedRank, rank))
            failures.Enqueue($"{src.Width}x{src.Height}: the rank filter differs from the CPU");
        if (!gpu.TryMorphGrayBrick(src, 3, 3, true, out Pix? dilate))
            failures.Enqueue($"{src.Width}x{src.Height}: the dilation was declined");
        else if (!Pix.Equal(expectedDilate, dilate))
            failures.Enqueue($"{src.Width}x{src.Height}: the dilation differs from the CPU");
    }
}
