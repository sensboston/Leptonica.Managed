# Changelog

## Unreleased

- The general (unaligned) low-level rasterop, called with a source and dest that are both word aligned, gave
  wrong words for `PIX_SRC`, `PIX_SRC | PIX_DST`, `PIX_SRC & PIX_DST` and `PIX_SRC ^ PIX_DST` on machines with
  128- or 256-bit SIMD: with a shift of 0 its vector loops ORed the next source word in, which the scalar
  loops mask out. `rasteropLow` never sends such rectangles there (they go to the aligned blitters), so no
  public call was affected. A shift of 0 now keeps to the scalar loops.
- Tests: the general rasterop with a shift of 0, for every op that reads the source, at widths that are not a
  multiple of the vector size.

## 1.1.4

- Reading a 1 bpp (P4) PNM image failed with "read error in 4" when the first raster byte had the value of a
  whitespace character (0x09 to 0x0d or 0x20). P4 has no maxval, so the reader took that byte for part of the
  header and the raster came up one byte short. The reader now takes exactly one whitespace byte after the
  height, as the format says.
- `Pix.RasteropHip`, `Pix.RasteropIP` and `Pix.Translate` threw `IndexOutOfRangeException` when the horizontal shift was a
  whole line or more. The band is now filled with the color brought in, as the shift implies.
- Tests: the rasterop tests now cover shifts of any size.

## 1.1.3

- `Pix.Convolve` with an 8 bpp source, 8 bpp output and a normalized kernel (the fast path, taken on every
  x64 and ARM64 machine with 128-bit SIMD) wrote up to 12 bytes past the end of a scratch array, and read as
  many past the end of the bordered source raster, when the bordered raster was not a multiple of 4 words
  long. The bytes written landed in the header of the next object on the managed heap. The last 1 to 3 words
  are now converted one byte at a time; the results are unchanged.
- Tests: a bounds audit. Every raster made by an operation can be placed between canary arrays on the pinned
  object heap (an internal allocator hook, `Pix.SetRasterAllocator`), which are checked after the operation.
  The new tests run morphology (rasterop and DWA), seedfill, scaling, rotation, conversion, thresholding,
  rasterops and the PNG, JPEG and TIFF decoders this way on images 1 to 70 pixels wide. The `tools/RasterGuard`
  console tool runs the full sweep: about 140 operations on 1, 8 and 32 bpp images of every width from 1 to
  200 and height from 1 to 50 and on larger images, in worker processes that are restarted after a crash,
  with the canaries or with the runtime's heap verification (`DOTNET_HeapVerify=1`) for buffers that are not
  rasters.

## 1.1.2

- Host copies keep the managed array pinned until the transfer has finished. On OpenCL, ILGPU 1.5.3 enqueues
  host copies without blocking (`clEnqueueWriteBuffer` and `clEnqueueReadBuffer` with `blocking=false`), but
  the array was pinned only while the copy was enqueued and the stream was synchronized later. A compacting
  garbage collection in between could move the array (the data of a small image, a kernel's coefficients):
  the driver then read stale memory or wrote into memory the collector had reused, corrupting the heap. The
  copy is now synchronized before the array is unpinned.
- GPU path thread safety. The buffer pool allocated, cleared and freed device memory outside the lock that
  serializes the use of the accelerator, so these driver calls could overlap kernel launches and copies on
  other threads, and an accelerator could be disposed while other threads still used it. An application that
  processes many pages in parallel with the GPU path on saw rare access violations inside the runtime with the
  CUDA driver loaded; these races are the likely cause there. Every use of the accelerator and its memory now takes the same lock, with the device
  context bound to the calling thread for that section only. Disposing an accelerator (`LeptGpu.Shutdown`, a
  new configuration, process exit) waits for the operation in progress, so a device that hangs also holds up
  the exit; operations that start later run on the CPU instead of using freed driver objects. Disposal
  releases every part even when one of them throws, and a buffer is freed when clearing or filling it fails.
- `LeptGpu.Shutdown` is safe to call more than once and in any state. 1.1.1 registered a lambda on
  `AppDomain.ProcessExit` and never removed it; with the library loaded into several collectible
  `AssemblyLoadContext`s the handler ran at exit for each copy, also for a copy whose static state was
  already torn down, and `lock` on its null lock field threw `ArgumentNullException`. After the exit handler
  has run no accelerator is probed or created again: threads still working at exit stay on the CPU, and in
  `GpuMode.ForceGpu` `LeptGpu.Warmup` returns false.
- A copy of the library in a collectible `AssemblyLoadContext` can be unloaded: the accelerators are released
  when the context unloads, and the `AppDomain.ProcessExit` handler, which kept the context alive, is removed
  then.
- Tests: host copies of many small images while another thread forces compacting collections, on OpenCL,
  CUDA and the ILGPU CPU accelerator where present; many threads sharing one accelerator (the ILGPU CPU
  accelerator, and the hardware GPU when there is one) must get the single-threaded results; disposal and
  `LeptGpu.Shutdown` while other threads run; `Shutdown` twice and after a torn state; loading into a
  collectible context, using the GPU path, unloading and checking that the context is collected.

## 1.1.1

- TIFF reader robustness (found by fuzzing a program that reads untrusted images). A malformed TIFF now
  ends in the documented failure of the C functions, `null` from `Pix.ReadMemTiff` and the like, or a
  `LeptonicaException` where the C function reports an error (so `LeptCompat.CallOrNull` returns null).
  Before, such files leaked `IndexOutOfRangeException`, `OverflowException`, `InvalidCastException`,
  `FormatException`, `IOException` and `OutOfMemoryException`, and some allocated by an untrusted tag count
  or strip size (a 957-byte file asked for gigabytes). Tag counts, the number of directory entries and
  strips, and the offsets and sizes of strips are now checked against the length of the stream before
  anything is allocated, and the size of the image is checked against the size of the file for each
  compression. Valid files read exactly as before.
- The JPEG marker reader checks the table number of a DHT marker before it uses it as an index, and the
  Huffman decoder checks the table numbers named by a scan header (the error is the libjpeg "no such table"
  error, not an index error).
- A damaged zlib stream in a PNG file ends in the documented failure; before, the runtime inflater's
  exception could escape.
- Tests: regression files for the TIFF failures, and deterministic mutation tests (fixed seeds, bounded
  iterations) of the TIFF, PNG, JPEG, BMP, PNM, GIF and SPIX readers. Known limit: the WebP decoder still
  allocates the whole image that a damaged header asks for (up to 16383 x 16383), because a valid WebP
  can be tiny for its size, so the size cannot be checked against the length of the file. The JPEG 2000
  decoder is bounded by `DecoderLimits` (1 Gpixel by default), and a JPEG header can likewise ask for a
  large image (hundreds of MB seen in fuzzing).
- `LeptGpu.CpuOnlyScope()`: runs the current async flow on the CPU only, without a GPU probe, until the
  scope is disposed. The global `LeptGpu.Mode` is not changed; scopes nest and are thread safe.
- GPU feature switch for trimmed and NativeAOT applications: set `<LeptonicaGpuSupport>false</LeptonicaGpuSupport>`
  in the project (the package carries a `buildTransitive` file that maps it to the runtime switch
  `Leptonica.Managed.Gpu.IsSupported`, with `Trim="true"`). The GPU path and ILGPU are then removed from the
  output and their trim and AOT warnings go away (a small NativeAOT program: 6.6 MB to 1.8 MB). The default
  is unchanged. On net8.0 the switch is declared with an embedded `ILLink.Substitutions.xml`, on net9.0 and
  later with `FeatureSwitchDefinition`. `LeptGpu.IsSupported` reports the state at run time.
- `GpuMode.Auto` does not probe for a GPU in the browser, on WASI, iOS and tvOS, and in a 32-bit process:
  `LeptGpu.Mode` returns `CpuOnly` there.

## 1.1.0

- Overloads that write into an existing image, for code that calls the same function once per
  connected component or text line and wants to avoid the allocation. They are managed additions
  (the C functions have no such argument) and give results identical to the allocating versions
  in every field (pixels, pad bits, resolution, colormap, text):
  - `Pix.Reshape(width, height, depth)` resets an image to the state of `Pix.Create` with a new
    size and depth; the raster array is kept when the number of words is unchanged.
  - `Pix.DistanceFunction(connectivity, outdepth, boundcond, pixd)`.
  - `Pix.ClipRectangle(box, pixd, out pboxc)`: returns null and leaves `pixd` alone when the box
    does not overlap the image.
  - `Pix.ConvertTo8(cmapflag, pixd)`.
  `pixd` is reshaped as needed and must not be the source image (`ArgumentException`).
  `Pix.CountPixels` and `Pix.Convert1To8(pixd, ...)` already allocate nothing.
- Faster foreground scans and pixel counts: `ScanForForeground`, `ClipToForeground`,
  `ScanForEdge`, `CountByRow`, `CountByColumn` and `CountPixelsInRect` work on whole words, and
  the gray seedfill and the 16 bpp distance helpers index arrays directly. Results are identical;
  tests compare them with the previous pixel loops on random images.

## 1.0.3

- C error semantics for code that ports C programs using Leptonica. Where the C library prints
  "Error in {func}: ..." and returns NULL or an error code, Leptonica.Managed throws: a
  `LeptonicaException`, or for invalid input the new `LeptonicaArgumentException`. The new
  `LeptCompat.CallOrNull(...)` returns null and `LeptCompat.CallOrError(...)` returns 1 in those cases,
  as the C function would; any other exception still propagates (it is a bug, not a C error path).
  `LeptCompat.IsCError(e)` tells the two apart.
- `LeptonicaArgumentException` derives from `ArgumentException`, so existing `catch (ArgumentException)`
  blocks work as before. Only code that checks the exact type (`GetType() == typeof(ArgumentException)`,
  xUnit `Assert.Throws<ArgumentException>`) sees the difference; use `Assert.ThrowsAny<ArgumentException>`.

## 1.0.2

- TIFF output is now byte-identical to native Leptonica with libtiff for 1 bpp images without text (G4, G3, RLE,
  PackBits, LZW): the classic TIFF header is 8 bytes (it was written as 16 bytes, which left 8 zero bytes
  before the first strip), and the X and Y resolution rationals are computed like libtiff 4.x
  (300 is stored as 300/1).
- `Pix.ExtractG4DataFromFile` returns the bytes between the header and the directory, like
  `extractG4DataFromFile`: for a strip of odd length this includes the padding byte, so the G4 data of
  `GenerateCIData` and `GenerateCIDataForPdf` matches native Leptonica.

## 1.0.1

- Faster JPEG decoding: a new baseline Huffman decoder, bit-exact with the previous one
  (decoding marge.jpg takes about 15% less time on one thread).
- Faster TIFF G4 decoding: a new CCITT Group 4 decoder, bit-exact with the previous one,
  messages and damaged-data behaviour included (reading a G4 page takes about a third less time).
- GPU kernels are compiled without loading debug symbols: no more first-chance
  `BadImageFormatException` messages in the debugger output when the GPU is used.
- Explorer sample: the window fits the screen's working area on small or scaled screens.

## 1.0.0

First release: a fully managed C# implementation of Leptonica 1.87.0 for .NET 8 and .NET 10.

- More than 97% of the public functions of Leptonica 1.87.0, with the same results as the C
  library; Leptonica's regression tests are ported and compared with the golden files of the C
  library in CI on Windows x64, Linux x64 and Linux ARM64.
- Managed image codecs: PNG, JPEG, TIFF (including G3, G4, LZW, ZIP, JPEG and multipage), GIF,
  BMP, PNM, WebP, JPEG 2000 and SPIX; PDF and PostScript output.
- SIMD (Vector128 and Vector256) and multithreading in the hot paths; GPU kernels through ILGPU
  (CUDA or OpenCL) for some operations, used automatically when a GPU is present.
- XML documentation for every public member.
