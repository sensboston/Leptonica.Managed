using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace RasterGuard;

/// <summary>
/// Allocator of rasters and of FPix and DPix data that surrounds every array with canary arrays
/// and checks them later.
/// </summary>
/// <remarks>
/// Each raster is allocated on the pinned object heap between two canary arrays, so that the
/// three arrays lie next to each other in memory exactly as consecutive objects on the managed
/// heap do. A write past the end of the raster then lands in the alignment padding of the raster,
/// the header of the next array or its words, which is what corrupts the heap in a real program.
/// Pinned arrays never move, so their addresses can be compared and read directly. The layout
/// assumed is that of a 64-bit runtime: an 8-byte object header in front of the method table
/// pointer, then the length in an 8-byte field, then the elements.
/// </remarks>
internal sealed unsafe class CanaryRasters
{
    /// <summary>
    /// Words in each canary array: 64 bytes, longer than the widest vector store (32 bytes)
    /// plus the 24 bytes of array header that follow the end of a raster.
    /// </summary>
    private const int CanaryWords = 16;

    /// <summary>Value of every canary word; any other value means something wrote there.</summary>
    private const uint CanaryValue = 0xC3A5C3A5u;

    /// <summary>
    /// Value given to the words of a raster that is requested without zeroing, so that code which
    /// reads them before writing them sees garbage, as it may with a real uninitialized array.
    /// </summary>
    private const uint UninitializedValue = 0x5A5AA5A5u;

    /// <summary>Bytes from an array reference (its method table pointer) to its first element.</summary>
    private const int ElementsOffset = 16;

    /// <summary>Bytes of the object header in front of an array reference.</summary>
    private const int ObjectHeaderSize = 8;

    /// <summary>Attempts to get three adjacent arrays before the allocation is given up.</summary>
    private const int MaxPlacementAttempts = 16;

    private static readonly nint UIntArrayMethodTable = typeof(uint[]).TypeHandle.Value;

    private readonly object _lock = new();
    private readonly List<Guarded> _rasters = new();
    private readonly List<Array> _all = new();
    private readonly List<object> _rejected = new();

    /// <summary>Rasters allocated without canaries because no adjacent placement was found.</summary>
    public long Unguarded { get; private set; }

    /// <summary>Rasters allocated with canaries since the program started.</summary>
    public long Allocated { get; private set; }

    /// <summary>Allocates a raster of exactly <paramref name="words"/> words between two canaries.</summary>
    public uint[] Allocate(int words, bool clear) => Allocate<uint>(words, clear);

    /// <summary>Allocates the data of a FPix, <paramref name="count"/> floats, between two canaries.</summary>
    public float[] AllocateFloats(int count, bool clear) => Allocate<float>(count, clear);

    /// <summary>Allocates the data of a DPix, <paramref name="count"/> doubles, between two canaries.</summary>
    public double[] AllocateDoubles(int count, bool clear) => Allocate<double>(count, clear);

    /// <summary>Allocates an array of exactly <paramref name="count"/> elements between two canaries.</summary>
    private T[] Allocate<T>(int count, bool clear) where T : unmanaged
    {
        lock (_lock) {
            for (int attempt = 0; attempt < MaxPlacementAttempts; attempt++) {
                uint[] lead = NewCanary();
                T[] data = GC.AllocateArray<T>(count, pinned: true);
                uint[] tail = NewCanary();
                if (Address(data) == NextObject(lead) && Address(tail) == NextObject(data)) {
                    if (!clear)
                        FillUninitialized(data);
                    _rasters.Add(new Guarded(lead, data, typeof(T).Name, count, sizeof(T), typeof(T[]).TypeHandle.Value, tail,
                        *(nint*)(Address(tail) - ObjectHeaderSize), *End(data)));
                    _all.Add(data);
                    Allocated++;
                    return data;
                }
                // Keep the misplaced arrays alive until the end of the case, so that the next
                // attempt does not get the same gap again.
                _rejected.Add(lead);
                _rejected.Add(data);
                _rejected.Add(tail);
            }
            Unguarded++;
            T[] plain = GC.AllocateArray<T>(count, pinned: true);
            if (!clear)
                FillUninitialized(plain);
            _all.Add(plain);
            return plain;
        }
    }

    /// <summary>
    /// Checks the canaries of every raster allocated since the last call, returns a description
    /// of each damaged one, and forgets them all.
    /// </summary>
    public List<string> CheckAndReset()
    {
        var damage = new List<string>();
        lock (_lock) {
            foreach (Guarded g in _rasters)
                Check(g, damage);
            _rasters.Clear();
            _all.Clear();
            _rejected.Clear();
        }
        return damage;
    }

    /// <summary>
    /// The length and an FNV-1a hash of the words of every raster allocated since the last
    /// <see cref="CheckAndReset"/>, guarded or not, in the order they were allocated.
    /// </summary>
    public List<(int Words, ulong Hash)> Contents()
    {
        lock (_lock) {
            var contents = new List<(int, ulong)>(_all.Count);
            foreach (Array data in _all)
                contents.Add((data.Length, Fnv.Hash(Bytes(data))));
            return contents;
        }
    }

    private static uint[] NewCanary()
    {
        uint[] canary = GC.AllocateArray<uint>(CanaryWords, pinned: true);
        canary.AsSpan().Fill(CanaryValue);
        return canary;
    }

    /// <summary>Gives every 4 bytes of a new array the value of an uninitialized word.</summary>
    private static void FillUninitialized<T>(T[] data) where T : unmanaged =>
        System.Runtime.InteropServices.MemoryMarshal.Cast<T, uint>(data.AsSpan()).Fill(UninitializedValue);

    /// <summary>The bytes of the elements of a pinned array of unmanaged values.</summary>
    private static ReadOnlySpan<byte> Bytes(Array data) =>
        new((void*)(Address(data) + ElementsOffset), checked((int)Buffer.ByteLength(data)));

    private static void Check(Guarded g, List<string> damage)
    {
        // The length is that of the request: the length field itself may be damaged.
        int n = g.Length;
        nint data = Address(g.Data);
        nint tail = Address(g.Tail);
        // The type is taken from the record: a damaged method table would crash GetType.
        string where = $"{g.ElementType} array of {n} elements";

        for (int i = 0; i < CanaryWords; i++) {
            if (g.Lead[i] != CanaryValue) {
                damage.Add($"{where}: word {i - CanaryWords} before the header of the array (lead canary) is 0x{g.Lead[i]:X8}");
                break;
            }
        }
        if (*(nint*)data != g.MethodTable)
            damage.Add($"{where}: method table of the array is 0x{*(nint*)data:X}");
        if (*(long*)(data + 8) != n)
            damage.Add($"{where}: length field of the array is 0x{*(long*)(data + 8):X}");

        // The padding to 8 bytes after the last element, if any, is one word.
        uint* end = (uint*)(data + ElementsOffset + (nint)((long)n * g.ElementSize));
        if ((long)n * g.ElementSize % 8 != 0 && *end != g.Padding)
            damage.Add($"{where}: the 4 bytes after the last element (alignment padding) are 0x{*end:X8}");
        if (*(nint*)(tail - ObjectHeaderSize) != g.TailHeader)
            damage.Add($"{where}: object header of the next array is 0x{*(nint*)(tail - ObjectHeaderSize):X}");
        if (*(nint*)tail != UIntArrayMethodTable)
            damage.Add($"{where}: method table of the next array is 0x{*(nint*)tail:X}");
        if (*(long*)(tail + 8) != CanaryWords)
            damage.Add($"{where}: length field of the next array is 0x{*(long*)(tail + 8):X}");
        for (int i = 0; i < CanaryWords; i++) {
            if (g.Tail[i] != CanaryValue) {
                damage.Add($"{where}: canary word {i} of the next array is 0x{g.Tail[i]:X8}");
                break;
            }
        }
    }

    /// <summary>The address of the 4 bytes after the last element of a pinned array.</summary>
    private static uint* End(Array array) => (uint*)(Address(array) + ElementsOffset + (nint)Buffer.ByteLength(array));

    /// <summary>The address of an object reference, that is of its method table pointer.</summary>
    private static nint Address(object o) => Unsafe.As<object, nint>(ref o);

    /// <summary>Where the reference of the object allocated right after an array would be.</summary>
    private static nint NextObject(Array array)
    {
        long bytes = (Buffer.ByteLength(array) + 7) & ~7L;
        return Address(array) + ElementsOffset + (nint)bytes + ObjectHeaderSize;
    }

    private sealed record Guarded(uint[] Lead, Array Data, string ElementType, int Length, int ElementSize, nint MethodTable, uint[] Tail, nint TailHeader, uint Padding);
}

/// <summary>The 64-bit FNV-1a hash, enough to tell two byte sequences apart in a report.</summary>
internal static class Fnv
{
    /// <summary>The FNV-1a offset basis.</summary>
    public const ulong Basis = 14695981039346656037UL;

    /// <summary>The FNV-1a prime.</summary>
    private const ulong Prime = 1099511628211UL;

    /// <summary>The hash of the bytes, continuing from <paramref name="hash"/>.</summary>
    public static ulong Hash(ReadOnlySpan<byte> bytes, ulong hash = Basis)
    {
        foreach (byte b in bytes)
            hash = (hash ^ b) * Prime;
        return hash;
    }
}
