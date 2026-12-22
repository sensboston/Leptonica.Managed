using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Leptonica;

namespace RasterGuard;

/// <summary>
/// Bounds audit of the raster code.
/// </summary>
/// <remarks>
/// <para>Usage: <c>RasterGuard [--processes N] [--widths LIST] [--heights LIST] [--mode canary|heap] [--filter TEXT] [--force-parallel]</c></para>
/// <para>Every case runs one operation on random images of one size. In canary mode each raster
/// made during the case is placed between canary arrays (see <see cref="CanaryRasters"/>), which
/// are checked after the case. In heap mode the normal allocator is used and the managed heap is
/// collected after each case; run it with <c>DOTNET_HeapVerify=1</c> so the runtime verifies every
/// object on the heap, which also covers buffers that are not rasters.</para>
/// <para>The cases are split over worker processes. When a worker dies (a corrupted heap usually
/// ends in an access violation inside the garbage collector) the case it was running is reported
/// and the worker is restarted after it.</para>
/// </remarks>
internal static class Program
{
    /// <summary>
    /// True for the exceptions the library throws where the C function reports an error
    /// and returns null, as for parameters an operation does not accept.
    /// </summary>
    public static bool IsRejection(Exception e) => e is LeptonicaException or LeptonicaArgumentException;

    /// <summary>Lines of a crashed worker's error output kept in the report.</summary>
    private const int CrashTailLines = 30;

    private static int Main(string[] args)
    {
        var options = Options.Parse(args);
        if (options.WorkerShard >= 0)
            return Worker.Run(options);
        return Drive(options);
    }

    private static int Drive(Options options)
    {
        Console.WriteLine($"Vector128 accelerated: {System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated}, " +
                          $"Vector256 accelerated: {System.Runtime.Intrinsics.Vector256.IsHardwareAccelerated}, " +
                          $"Avx2: {System.Runtime.Intrinsics.X86.Avx2.IsSupported}, mode: {options.Mode}");
        Console.WriteLine($"cases: {Worker.CaseCount(options)} in {options.Processes} processes");
        var watch = Stopwatch.StartNew();
        var results = new ShardResult[options.Processes];
        Parallel.For(0, options.Processes, new ParallelOptions { MaxDegreeOfParallelism = options.Processes },
                     shard => results[shard] = RunShard(options, shard));

        var totals = new Dictionary<string, Counts>();
        foreach (ShardResult r in results) {
            foreach (KeyValuePair<string, Counts> kv in r.Counts) {
                if (!totals.TryGetValue(kv.Key, out Counts? t))
                    totals[kv.Key] = t = new Counts();
                t.Add(kv.Value);
            }
        }
        Console.WriteLine();
        Console.WriteLine($"{"operation",-34} {"cases",8} {"threw",8} {"damaged",8} {"crashed",8}");
        foreach (KeyValuePair<string, Counts> kv in totals.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            Console.WriteLine($"{kv.Key,-34} {kv.Value.Ran,8} {kv.Value.Threw,8} {kv.Value.Damaged,8} {kv.Value.Crashed,8}");
        Counts all = new();
        foreach (Counts c in totals.Values)
            all.Add(c);
        long unguarded = results.Sum(r => r.Unguarded), allocated = results.Sum(r => r.Allocated);
        Console.WriteLine($"{"total",-34} {all.Ran,8} {all.Threw,8} {all.Damaged,8} {all.Crashed,8}");
        Console.WriteLine($"guarded rasters: {allocated}, unguarded (no adjacent placement): {unguarded}, time {watch.Elapsed:hh\\:mm\\:ss}");
        foreach (string line in results.SelectMany(r => r.Findings).Take(400))
            Console.WriteLine(line);
        return all.Damaged + all.Crashed == 0 ? 0 : 1;
    }

    private static ShardResult RunShard(Options options, int shard)
    {
        var result = new ShardResult();
        string progress = Path.Combine(Path.GetTempPath(), $"rasterguard-{Environment.ProcessId}-{shard}.progress");
        long start = 0;
        while (true) {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string a in options.WorkerArgs(shard, start, progress))
                psi.ArgumentList.Add(a);
            using Process p = Process.Start(psi)!;
            var errors = new StringBuilder();
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (errors) errors.AppendLine(e.Data); };
            p.BeginErrorReadLine();
            string? line;
            bool finished = false;
            while ((line = p.StandardOutput.ReadLine()) != null) {
                if (line.StartsWith("COUNT\t", StringComparison.Ordinal)) {
                    string[] f = line.Split('\t');
                    result.Get(f[1]).Add(new Counts { Ran = int.Parse(f[2]), Threw = int.Parse(f[3]), Damaged = int.Parse(f[4]) });
                } else if (line.StartsWith("GUARD\t", StringComparison.Ordinal)) {
                    string[] f = line.Split('\t');
                    result.Allocated += long.Parse(f[1]);
                    result.Unguarded += long.Parse(f[2]);
                } else if (line == "DONE") {
                    finished = true;
                } else {
                    result.Findings.Add(line);
                }
            }
            p.WaitForExit();
            if (finished && p.ExitCode == 0)
                break;

            long crashed = File.Exists(progress) ? long.Parse(File.ReadAllText(progress).Trim('\0', ' ', '\r', '\n')) : start;
            string caseName = Worker.Describe(options, crashed);
            result.Get(Worker.OperationName(options, crashed)).Crashed++;
            string[] tail = errors.ToString().Split('\n').TakeLast(CrashTailLines).ToArray();
            result.Findings.Add($"CRASH exit 0x{p.ExitCode:X8} in case {crashed}: {caseName}\n    " + string.Join("\n    ", tail));
            start = crashed + 1;
        }
        File.Delete(progress);
        return result;
    }

    private sealed class ShardResult
    {
        public Dictionary<string, Counts> Counts { get; } = new();
        public List<string> Findings { get; } = new();
        public long Allocated { get; set; }
        public long Unguarded { get; set; }

        public Counts Get(string name)
        {
            if (!Counts.TryGetValue(name, out Counts? c))
                Counts[name] = c = new Counts();
            return c;
        }
    }
}

/// <summary>Counts of cases of one operation.</summary>
internal sealed class Counts
{
    public int Ran { get; set; }
    public int Threw { get; set; }
    public int Damaged { get; set; }
    public int Crashed { get; set; }

    public void Add(Counts other)
    {
        Ran += other.Ran;
        Threw += other.Threw;
        Damaged += other.Damaged;
        Crashed += other.Crashed;
    }
}

/// <summary>Command line options.</summary>
internal sealed class Options
{
    public int Processes { get; private set; } = Math.Max(1, Environment.ProcessorCount - 1);
    public int[] Widths { get; private set; } = Enumerable.Range(1, 200).ToArray();
    public int[] Heights { get; private set; } = Enumerable.Range(1, 50).ToArray();
    public string Mode { get; private set; } = "canary";
    public string? Filter { get; private set; }
    public bool ForceParallel { get; private set; }
    public int WorkerShard { get; private set; } = -1;
    public long WorkerStart { get; private set; }
    public string? ProgressFile { get; private set; }

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++) {
            string v = i + 1 < args.Length ? args[i + 1] : "";
            switch (args[i]) {
            case "--processes": o.Processes = int.Parse(v); i++; break;
            case "--widths": o.Widths = ParseList(v); i++; break;
            case "--heights": o.Heights = ParseList(v); i++; break;
            case "--mode": o.Mode = v; i++; break;
            case "--filter": o.Filter = v; i++; break;
            case "--force-parallel": o.ForceParallel = true; break;
            case "--worker": o.WorkerShard = int.Parse(v); i++; break;
            case "--start": o.WorkerStart = long.Parse(v); i++; break;
            case "--progress": o.ProgressFile = v; i++; break;
            default: throw new ArgumentException($"unknown option {args[i]}");
            }
        }
        return o;
    }

    /// <summary>Parses "1-5,8,16" or "100-1000/50" (from 100 to 1000 in steps of 50) into a list of integers.</summary>
    private static int[] ParseList(string text)
    {
        var list = new List<int>();
        foreach (string part in text.Split(',')) {
            string[] stepped = part.Split('/');
            int step = stepped.Length > 1 ? int.Parse(stepped[1]) : 1;
            string[] r = stepped[0].Split('-');
            for (int k = int.Parse(r[0]); k <= int.Parse(r[^1]); k += step)
                list.Add(k);
        }
        return list.ToArray();
    }

    public IEnumerable<string> WorkerArgs(int shard, long start, string progress)
    {
        yield return "--processes"; yield return Processes.ToString();
        yield return "--widths"; yield return string.Join(",", Widths);
        yield return "--heights"; yield return string.Join(",", Heights);
        yield return "--mode"; yield return Mode;
        if (Filter != null) { yield return "--filter"; yield return Filter; }
        if (ForceParallel) yield return "--force-parallel";
        yield return "--worker"; yield return shard.ToString();
        yield return "--start"; yield return start.ToString();
        yield return "--progress"; yield return progress;
    }
}

/// <summary>Runs the cases of one shard in this process.</summary>
internal static class Worker
{
    /// <summary>Densities of the foreground of random binary images.</summary>
    private static readonly double[] Densities = { 0.0, 0.03, 0.5, 0.97, 1.0 };

    private static List<Operation> SelectedOperations(Options o)
    {
        if (o.Filter == "selftest")
            return SelfTest;
        return Operations.All.Where(op => o.Filter == null || op.Name.Contains(o.Filter, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>
    /// Operations that write one word just past the end or before the start of a raster, to show that
    /// the canaries catch it (run with <c>--filter selftest</c>; every case must be reported).
    /// </summary>
    private static readonly List<Operation> SelfTest = new() {
        new Operation("selftest word n", 8, c => Poke(c.P, c.P.Data.Length)),
        new Operation("selftest word n+1", 8, c => Poke(c.P, c.P.Data.Length + 1)),
        new Operation("selftest word -1", 8, c => Poke(c.P, -1)),
        new Operation("selftest word -3", 8, c => Poke(c.P, -3)),
        // Reaches the method table of the next object whatever the alignment: in heap mode the
        // heap verification must stop the worker, which is then reported as crashed.
        new Operation("selftest words n..n+3", 8, c => {
            for (int k = 0; k < 4; k++)
                Poke(c.P, c.P.Data.Length + k);
        }),
    };

    private static void Poke(Pix pix, int index)
    {
        ref uint first = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(pix.Data);
        System.Runtime.CompilerServices.Unsafe.Add(ref first, (nint)index) ^= 0xFFFFFFFFu;
    }

    public static long CaseCount(Options o) => (long)SelectedOperations(o).Count * o.Widths.Length * o.Heights.Length;

    private static (Operation op, int w, int h) Decode(Options o, List<Operation> ops, long index)
    {
        int hi = (int)(index % o.Heights.Length);
        long rest = index / o.Heights.Length;
        int wi = (int)(rest % o.Widths.Length);
        int opIndex = (int)(rest / o.Widths.Length);
        return (ops[opIndex], o.Widths[wi], o.Heights[hi]);
    }

    public static string OperationName(Options o, long index) => Decode(o, SelectedOperations(o), index).op.Name;

    public static string Describe(Options o, long index)
    {
        (Operation op, int w, int h) = Decode(o, SelectedOperations(o), index);
        return $"{op.Name}, {w} x {h} x {op.Depth}";
    }

    public static int Run(Options o)
    {
        // The audit is about the CPU code; images this small would not go to a GPU anyway.
        LeptGpu.Mode = GpuMode.CpuOnly;
        // Split even small images into row bands over threads, to check the band limits.
        if (o.ForceParallel)
            LeptParallel.MinWorkThreshold = 0;
        List<Operation> ops = SelectedOperations(o);
        long count = CaseCount(o);
        var counts = new Dictionary<string, Counts>();
        var canaries = new CanaryRasters();
        bool canaryMode = o.Mode == "canary";
        using var progress = new FileStream(o.ProgressFile!, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        byte[] progressBuffer = new byte[24];

        for (long index = o.WorkerShard; index < count; index += o.Processes) {
            if (index < o.WorkerStart)
                continue;
            WriteProgress(progress, progressBuffer, index);
            (Operation op, int w, int h) = Decode(o, ops, index);
            if (!counts.TryGetValue(op.Name, out Counts? c))
                counts[op.Name] = c = new Counts();
            c.Ran++;

            if (canaryMode)
                Pix.SetRasterAllocator(canaries.Allocate);
            try {
                var rng = new Random((int)index);
                var inputs = new Inputs(RandomPix(rng, w, h, op.Depth), RandomPix(rng, w, h, op.Depth), rng);
                op.Run(inputs);
            } catch (Exception e) when (Program.IsRejection(e)) {
                // The first rejection of each operation is shown, to tell parameters the
                // operation rejects from a harness mistake.
                if (c.Threw++ == 0)
                    Console.WriteLine($"first rejection of {op.Name} ({w} x {h}): {e.Message}");
            } catch (Exception e) when (e is not OutOfMemoryException) {
                // Any other exception is a bug of its own, often a checked index past the end.
                c.Threw++;
                c.Damaged++;
                Console.WriteLine($"EXCEPTION case {index}: {op.Name}, {w} x {h} x {op.Depth}: {e}");
            } finally {
                Pix.SetRasterAllocator(null);
            }

            if (canaryMode) {
                List<string> damage = canaries.CheckAndReset();
                if (damage.Count > 0) {
                    c.Damaged++;
                    foreach (string d in damage)
                        Console.WriteLine($"DAMAGE case {index}: {op.Name}, {w} x {h} x {op.Depth}: {d}");
                }
            } else {
                GC.Collect(0);
            }
        }
        foreach (KeyValuePair<string, Counts> kv in counts)
            Console.WriteLine($"COUNT\t{kv.Key}\t{kv.Value.Ran}\t{kv.Value.Threw}\t{kv.Value.Damaged}");
        Console.WriteLine($"GUARD\t{canaries.Allocated}\t{canaries.Unguarded}");
        Console.WriteLine("DONE");
        return 0;
    }

    private static void WriteProgress(FileStream progress, byte[] buffer, long index)
    {
        Array.Clear(buffer);
        Encoding.ASCII.GetBytes(index.ToString(), buffer);
        progress.Position = 0;
        progress.Write(buffer);
        progress.Flush();
    }

    /// <summary>A random image with zero pad bits; binary images get one of several densities.</summary>
    private static Pix RandomPix(Random rng, int w, int h, int depth)
    {
        Pix pix = Pix.Create(w, h, depth);
        uint[] data = pix.Data;
        if (depth == 1) {
            double density = Densities[rng.Next(Densities.Length)];
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    if (rng.NextDouble() < density)
                        pix.SetPixel(x, y, 1);
                }
            }
        } else {
            for (int i = 0; i < data.Length; i++)
                data[i] = (uint)rng.Next() ^ ((uint)rng.Next() << 16);
            if (depth == 8)
                pix.SetPadBits(0);
        }
        return pix;
    }
}
