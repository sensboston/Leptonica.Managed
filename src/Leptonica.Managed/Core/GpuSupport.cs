using System;
#if NET9_0_OR_GREATER
using System.Diagnostics.CodeAnalysis;
#endif

namespace Leptonica;

/// <summary>
/// Whether the GPU path (and with it ILGPU) is part of the application and can work on this platform.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IsFeatureEnabled"/> is a feature switch in the .NET sense. The AppContext switch
/// <c>Leptonica.Managed.Gpu.IsSupported</c> is true when it is not set. When an application is
/// published trimmed or with NativeAOT and the switch is set to false (MSBuild property
/// <c>LeptonicaGpuSupport</c>), the trimmer replaces the property with the constant false and
/// removes all the code that is only reachable through it, which is the whole GPU path and
/// ILGPU. Every entry into that code must be guarded by <see cref="IsFeatureEnabled"/> alone,
/// in an <c>if</c> of its own, so that the trimmer can see the constant.
/// </para>
/// </remarks>
internal static class GpuSupport
{
    /// <summary>Name of the AppContext switch.</summary>
    internal const string SwitchName = "Leptonica.Managed.Gpu.IsSupported";

    /// <summary>
    /// False when the application turned the GPU path off with the
    /// <c>Leptonica.Managed.Gpu.IsSupported</c> switch; true by default.
    /// </summary>
#if NET9_0_OR_GREATER
    [FeatureSwitchDefinition(SwitchName)]
#endif
    internal static bool IsFeatureEnabled { get; } = !AppContext.TryGetSwitch(SwitchName, out bool value) || value;

    /// <summary>
    /// False on platforms where ILGPU cannot work: the browser, WASI, iOS and tvOS, and
    /// processes that are not 64-bit.
    /// </summary>
    internal static bool IsPlatformSupported { get; } = ComputePlatformSupported();

    private static bool ComputePlatformSupported()
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi() || OperatingSystem.IsIOS() || OperatingSystem.IsTvOS())
            return false;
        return Environment.Is64BitProcess;
    }
}
