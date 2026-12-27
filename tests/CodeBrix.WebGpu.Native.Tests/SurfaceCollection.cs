using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// The tests that make swapchains; they run alone. The Vulkan loader looks a device up in the list of all devices of the
/// process when it makes a swapchain, and crashes there when another thread destroys a device at that moment (loader
/// 1.4.309, <c>vkCreateSwapchainKHR</c>).
/// </summary>
[CollectionDefinition(nameof(SurfaceCollection), DisableParallelization = true)]
public class SurfaceCollection
{
}
