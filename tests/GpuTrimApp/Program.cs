using System;
using Leptonica;

// Runs a few operations that the GPU can accelerate and prints a checksum of the results,
// so that the output with and without the GPU path can be compared.
Console.WriteLine($"LeptGpu.IsSupported = {LeptGpu.IsSupported}");
Console.WriteLine($"LeptGpu.Mode        = {LeptGpu.Mode}");

Pix pix = Pix.Create(2000, 1500, 8);
for (int y = 0; y < pix.Height; y++)
    for (int x = 0; x < pix.Width; x++)
        pix.SetPixel(x, y, (uint)((x * 7 + y * 13 + (x * y >> 6)) & 255));

Pix scaled = pix.ScaleLI(0.75f, 0.75f);
L_Kernel kel = L_Kernel.MakeGaussianKernel(2, 2, 1.0f, 1.0f);
Pix blurred = scaled.Convolve(kel, 8, 1);
Pix rotated = blurred.RotateAM(0.05f, L.L_BRING_IN_WHITE);

long sum = 0;
Pix[] results = { scaled, blurred, rotated };
foreach (Pix p in results)
    for (int y = 0; y < p.Height; y += 3)
        for (int x = 0; x < p.Width; x += 3)
        {
            p.GetPixel(x, y, out uint v);
            sum += v;
        }

Console.WriteLine($"checksum            = {sum}");
Console.WriteLine($"device              = {LeptGpu.ActiveDeviceName ?? "none (CPU)"}");
