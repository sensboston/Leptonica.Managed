using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Leptonica;
using Leptonica.Managed.Tests.Reg;
using Xunit;

namespace Leptonica.Managed.Tests.IOTests;

/// <summary>
/// Deterministic mutation fuzzing of the image readers: fixed seeds, a bounded number of
/// iterations. A reader may return null or throw a C error path exception
/// (<see cref="LeptCompat.IsCError"/>); anything else, or a slow or huge read, is a failure.
/// </summary>
internal static class MutationFuzz
{
    public static byte[] Mutate(byte[] original, Random rng)
    {
        byte[] data = (byte[])original.Clone();
        int rounds = 1 + rng.Next(4);
        for (int r = 0; r < rounds && data.Length > 0; r++)
        {
            int kind = rng.Next(8);
            // Many readers keep their tables near the start or the end of the file.
            int pos = rng.Next(3) switch
            {
                0 => rng.Next(Math.Min(data.Length, 256)),
                1 => Math.Max(0, data.Length - 1 - rng.Next(Math.Min(data.Length, 256))),
                _ => rng.Next(data.Length),
            };
            switch (kind)
            {
                case 0: // flip one bit
                    data[pos] ^= (byte)(1 << rng.Next(8));
                    break;
                case 1: // random byte
                    data[pos] = (byte)rng.Next(256);
                    break;
                case 2: // small value
                    data[pos] = (byte)rng.Next(4);
                    break;
                case 3: // 0xff run: makes counts and sizes huge
                {
                    int n = Math.Min(1 + rng.Next(4), data.Length - pos);
                    for (int i = 0; i < n; i++)
                        data[pos + i] = 0xff;
                    break;
                }
                case 4: // zero run
                {
                    int n = Math.Min(1 + rng.Next(8), data.Length - pos);
                    for (int i = 0; i < n; i++)
                        data[pos + i] = 0;
                    break;
                }
                case 5: // truncate
                    data = data.AsSpan(0, pos).ToArray();
                    break;
                case 6: // delete a chunk
                {
                    int n = Math.Min(1 + rng.Next(16), data.Length - pos);
                    byte[] shorter = new byte[data.Length - n];
                    Array.Copy(data, 0, shorter, 0, pos);
                    Array.Copy(data, pos + n, shorter, pos, data.Length - pos - n);
                    data = shorter;
                    break;
                }
                default: // copy a chunk over another place
                {
                    int n = Math.Min(1 + rng.Next(16), data.Length - pos);
                    int to = rng.Next(data.Length - n + 1);
                    Array.Copy(data, pos, data, to, n);
                    break;
                }
            }
        }
        return data;
    }

    /// <summary>Runs the mutations of the given files; returns the failures (empty when none).</summary>
    public static List<string> Run(IEnumerable<string> files, int iterations, int seed,
        Action<byte[]> read, long maxMillisPerInput, long maxAllocatedBytes)
    {
        var failures = new List<string>();
        int fileIndex = 0;
        foreach (string file in files)
        {
            byte[] original = File.ReadAllBytes(file);
            var rng = new Random(seed + fileIndex++);
            for (int i = 0; i < iterations; i++)
            {
                byte[] data = Mutate(original, rng);
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                try
                {
                    read(data);
                }
                catch (Exception e) when (LeptCompat.IsCError(e))
                {
                    // The documented failure.
                }
                catch (Exception e) when (!LeptCompat.IsCError(e))
                {
                    string[] frames = (e.StackTrace ?? "").Split('\n');
                    string where = string.Join(" <- ", Array.ConvertAll(frames.AsSpan(0, Math.Min(3, frames.Length)).ToArray(), s => s.Trim()));
                    failures.Add($"{Path.GetFileName(file)} #{i}: {e.GetType().Name}: {e.Message} [{where}]");
                }
                sw.Stop();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                if (sw.ElapsedMilliseconds > maxMillisPerInput)
                    failures.Add($"{Path.GetFileName(file)} #{i}: {sw.ElapsedMilliseconds} ms");
                if (allocated > maxAllocatedBytes)
                    failures.Add($"{Path.GetFileName(file)} #{i}: allocated {allocated >> 20} MB");
                if (failures.Count > 20)
                    return failures;
            }
        }
        return failures;
    }

    public static string Describe(List<string> failures)
        => "Malformed input escaped as a raw exception or took too long:\n" + string.Join("\n", failures);
}
