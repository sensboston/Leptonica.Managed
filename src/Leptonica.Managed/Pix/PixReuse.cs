using System;

namespace Leptonica;

/*
 *  Managed additions: overloads that write into a caller-provided destination Pix,
 *  so that code which calls the same function many times (for example once per
 *  connected component or text line) does not allocate a new image per call.
 *
 *  These functions have no counterpart in the C library. For each of them, the
 *  result is identical to the one of the allocating function, in every field
 *  (pixels, pad bits, resolution, colormap, text, spp).
 */

public sealed partial class Pix
{
    /// <summary>
    /// Managed addition. Gives this pix the given size and depth and resets it to the state
    /// of <c>Pix.Create(width, height, depth)</c>: all pixels 0, no colormap, no text,
    /// resolution 0, default spp and unknown input format.
    /// </summary>
    /// <param name="width">New width in pixels; must be greater than 0.</param>
    /// <param name="height">New height in pixels; must be greater than 0.</param>
    /// <param name="depth">New depth: 1, 2, 4, 8, 16, 24 or 32.</param>
    /// <remarks>
    /// The raster array is kept when its length already fits the new size (same number of words);
    /// otherwise a new array is allocated. Use this to recycle one Pix across calls.
    /// Because <see cref="Data"/> is an exact-length array, the raster is never larger than needed.
    /// Anything that holds a reference to the previous <see cref="Data"/> array sees the new content.
    /// </remarks>
    /// <exception cref="ArgumentException">The size or depth is invalid, with the same limits as <see cref="Create"/>.</exception>
    public void Reshape(int width, int height, int depth)
    {
        const string func = "pixReshape";
        if ((depth != 1) && (depth != 2) && (depth != 4) && (depth != 8)
             && (depth != 16) && (depth != 24) && (depth != 32))
            throw Lept.Arg(func, "depth must be {1, 2, 4, 8, 16, 24, 32}");
        if (width <= 0)
            throw Lept.Arg(func, "width must be > 0");
        if (height <= 0)
            throw Lept.Arg(func, "height must be > 0");
        ulong wpl64 = ((ulong)width * (ulong)depth + 31) / 32;
        if (wpl64 > ((1UL << 24) - 1))
            throw Lept.Arg(func, "wpl >= 2^24");
        int newWpl = (int)wpl64;
        if (4UL * (ulong)newWpl * (ulong)height > ((1UL << 31) - 1))
            throw Lept.Arg(func, "requested bytes >= 2^31");

        int words = newWpl * height;
        if (data.Length == words)
            Array.Clear(data);
        else
            data = AllocateRaster(words, true);

        w = width;
        h = height;
        d = depth;
        wpl = newWpl;
        spp = (depth == 24 || depth == 32) ? 3 : 1;
        xres = 0;
        yres = 0;
        informat = L.IFF_UNKNOWN;
        special = 0;
        text = null;
        colormap = null;
    }

    /// <summary>
    /// Managed addition: <see cref="ClipRectangle(Box, out Box?)"/> that writes the clipped region into
    /// an existing image instead of allocating a new one.
    /// </summary>
    /// <param name="box">requested clipping region</param>
    /// <param name="pixd">destination, reshaped with <see cref="Reshape"/> to the size of the clipped box and the depth of this pix;
    /// it must not be this pix</param>
    /// <param name="pboxc">actual box of clipped region</param>
    /// <returns><paramref name="pixd"/>, or null if the rectangle does not intersect this pix (then <paramref name="pixd"/> is not changed)</returns>
    /// <remarks>The result is identical to the one of the allocating overload. No allocation happens
    /// when <paramref name="pixd"/> already has the same number of raster words.</remarks>
    /// <exception cref="ArgumentException"><paramref name="pixd"/> is this pix.</exception>
    public Pix? ClipRectangle(Box box, Pix pixd, out Box? pboxc)
    {
        const string func = "pixClipRectangle";
        pboxc = null;
        if (pixd == this)
            throw Lept.Arg(func, "pixd is the same as pixs");

        GetDimensions(out int w, out int h, out int d);
        Box? boxc = box.ClipToRectangleOrNull(w, h);
        if (boxc == null) {
            Log.Warning(func, "box doesn't overlap pix");
            return null;
        }
        boxc.GetGeometry(out int bx, out int by, out int bw, out int bh);

        pixd.Reshape(bw, bh, d);
        pixd.CopyResolution(this);
        pixd.CopyColormap(this);
        pixd.CopyText(this);
        pixd.Rasterop(0, 0, bw, bh, L.PIX_SRC, this, bx, by);

        pboxc = boxc;
        return pixd;
    }

    /// <summary>
    /// Managed addition: <see cref="ConvertTo8(bool)"/> that writes the result into an existing image.
    /// </summary>
    /// <param name="cmapflag">true if the result is to have a colormap; false otherwise</param>
    /// <param name="pixd">destination; it is reshaped (see <see cref="Reshape"/>) when its size or depth differ
    /// from the result; it must not be this pix</param>
    /// <returns><paramref name="pixd"/>, holding the same image as the allocating function returns</returns>
    /// <remarks>For 1 bpp and 8 bpp sources (the common cases) no image is allocated when <paramref name="pixd"/>
    /// already has the right size; other depths are converted as before and copied into <paramref name="pixd"/>.</remarks>
    /// <exception cref="ArgumentException">The depth is not valid, or <paramref name="pixd"/> is this pix.</exception>
    public Pix ConvertTo8(bool cmapflag, Pix pixd)
    {
        if (pixd == this)
            throw Lept.Arg("pixConvertTo8", "pixd is the same as pixs");
        int dep = Depth;
        if (dep != 1 && dep != 2 && dep != 4 && dep != 8 && dep != 16 && dep != 24 && dep != 32)
            throw Lept.Arg("pixConvertTo8", "depth not {1,2,4,8,16,24,32}");

        if (dep == 1 && !cmapflag) {
            if (pixd.Width != Width || pixd.Height != Height || pixd.Depth != 8 || pixd.Colormap != null) {
                pixd.Reshape(Width, Height, 8);
            }
            pixd.Text = null;
            Convert1To8(pixd, this, 255, 0);
            return pixd;
        }
        if (dep == 8 && ((Colormap != null) == cmapflag))
            return Copy(pixd, this);

        Pix pix1 = ConvertTo8(cmapflag);
        pixd.Reshape(pix1.Width, pix1.Height, pix1.Depth);
        return Copy(pixd, pix1);
    }
}
