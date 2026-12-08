# Changelog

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
