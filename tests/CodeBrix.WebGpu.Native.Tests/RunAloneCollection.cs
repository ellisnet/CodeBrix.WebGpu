using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// Tests that look at something the whole process shares - its GPU memory, the engine's log level and messages without a
/// name - and so run while no other test does.
/// </summary>
[CollectionDefinition(nameof(RunAloneCollection), DisableParallelization = true)]
public class RunAloneCollection
{
}
