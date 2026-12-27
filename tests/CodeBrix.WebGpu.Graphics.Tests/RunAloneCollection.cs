using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Test classes that must not run beside any other test, so this collection runs on its own (after the parallel ones,
/// one class at a time):
/// <list type="bullet">
/// <item>Tests that change the PROCESS-WIDE native log level and log callback (<see cref="GraphicsDiagnostics" />): the
/// engine calls the callback on whichever thread makes a WebGPU call, so while one is installed every other test's WebGPU
/// calls allocate the log messages on their own threads.</item>
/// <item>Tests that measure "allocates nothing once warm" with <see cref="System.GC.GetAllocatedBytesForCurrentThread" />:
/// while other test classes run in parallel, that per-thread figure now and then jumps by the unused rest of the thread's
/// allocation quantum (just under 8 KB) in a window where the thread allocates nothing - in arbitrary statements, with no
/// garbage collection in between, never when the tests run alone - and such a test fails without a real allocation.
/// Running alone makes that rare but not impossible on a busy machine, so these tests also measure through
/// <see cref="ZeroAllocation" /> (several independent measurements, the smallest must be zero).</item>
/// <item>Tests that bound how long a call takes (<see cref="FrameTimerTests" />): beside other tests a call also waits for
/// their work on the GPU and the processor.</item>
/// </list>
/// </summary>
[CollectionDefinition(nameof(RunAloneCollection), DisableParallelization = true)]
public sealed class RunAloneCollection
{
}
