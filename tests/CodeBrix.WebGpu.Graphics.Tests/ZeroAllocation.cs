using System;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The one way the "allocates nothing once warm" tests measure: the warm operation is measured
/// <see cref="Measurements" /> times, each time on its own, and the test asserts that the SMALLEST of those figures is
/// zero.
/// <para>
/// Why the minimum: the per-thread figure (<see cref="GC.GetAllocatedBytesForCurrentThread" />) now and then jumps by
/// the unused rest of the thread's allocation quantum (just under 8 KB) in a window where the thread allocates nothing -
/// a runtime artefact seen while the machine is busy, even with the tests in <see cref="RunAloneCollection" />. Such a
/// jump lands in one measurement and not in the next. A real allocation in the measured code happens on EVERY call, so
/// it shows in every measurement and the minimum stays above zero: the assertion proves as much as a single
/// measurement did, without the false failures.
/// </para>
/// <para>
/// The helper itself allocates nothing inside a window: the delegates are made by the caller before the first
/// measurement, and invoking a delegate does not allocate.
/// </para>
/// </summary>
internal static class ZeroAllocation
{
    /// <summary>How many independent measurements a test takes.</summary>
    public const int Measurements = 5;

    /// <summary>The bytes this thread allocated while <paramref name="operation" /> ran (one window).</summary>
    /// <param name="operation">The warm operation.</param>
    /// <returns>The allocated bytes reported for the current thread over the window.</returns>
    public static long Measure(Action operation)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        operation();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    /// <summary>Takes <see cref="Measurements" /> measurements and returns the smallest.</summary>
    /// <param name="measureOnce">Runs one round and returns the bytes of its own measured window (normally through
    /// <see cref="Measure" />, called inside the round so that frame or pass set-up stays outside the window).</param>
    /// <returns>The smallest of the measurements.</returns>
    public static long Minimum(Func<long> measureOnce)
    {
        long minimum = long.MaxValue;
        for (int index = 0; index < Measurements; index++) minimum = Math.Min(minimum, measureOnce());
        return minimum;
    }

    /// <summary>Measures <paramref name="operation" /> <see cref="Measurements" /> times and returns the smallest figure.</summary>
    /// <param name="operation">The warm operation, run once per measurement.</param>
    /// <returns>The smallest of the measurements.</returns>
    public static long MinimumOf(Action operation) => Minimum(() => Measure(operation));
}
