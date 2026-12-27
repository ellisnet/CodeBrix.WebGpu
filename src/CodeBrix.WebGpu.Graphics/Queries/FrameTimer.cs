using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>The settings of a <see cref="FrameTimer" />.</summary>
public sealed class FrameTimerOptions
{
    /// <summary>The most passes one frame can mark with <see cref="FrameTimer.Pass" /> (1 to <see cref="FrameTimer.MaxPasses" />); a further pass in the same frame is not timed. Default 16.</summary>
    public int MaxPasses { get; set; } = 16;

    /// <summary>How many recent frames the smoothed values average over (at least 1). Default 30.</summary>
    public int SmoothingFrames { get; set; } = 30;

    /// <summary>The label of the timer's query set and buffers, or null.</summary>
    public string Label { get; set; }
}

/// <summary>The GPU time of one marked pass. Passes marked with the same name in one frame are added together.</summary>
/// <param name="Name">The name given to <see cref="FrameTimer.Pass" />.</param>
/// <param name="GpuMilliseconds">The GPU milliseconds of the pass in the frame the GPU results come from.</param>
/// <param name="GpuMillisecondsSmoothed">The mean of the pass's GPU milliseconds over the recent measured frames.</param>
public sealed record PassTiming(string Name, double GpuMilliseconds, double GpuMillisecondsSmoothed);

/// <summary>
/// What a <see cref="FrameTimer" /> measured, read with <see cref="FrameTimer.Timings" />. CPU values are those of the
/// last frame that ended; GPU values ARRIVE A FEW FRAMES LATE (the results are mapped asynchronously and read at a later
/// <see cref="FrameTimer.BeginFrame" />) - <see cref="GpuFrame" /> says which frame they are from.
/// </summary>
public sealed class FrameTimings
{
    /// <summary>The frames the timer has ended (from 1; 0 before the first <see cref="FrameTimer.EndFrame" />).</summary>
    public long Frame { get; internal set; }

    /// <summary>CPU milliseconds from <see cref="FrameTimer.BeginFrame" /> to <see cref="FrameTimer.EndFrame" /> of the last frame.</summary>
    public double CpuMilliseconds { get; internal set; }

    /// <summary>The mean CPU milliseconds over the recent frames.</summary>
    public double CpuMillisecondsSmoothed { get; internal set; }

    /// <summary>True when the device has <see cref="FeatureName.TimestampQuery" />, so GPU times can be measured. When false every GPU value is null - "not available", never an error.</summary>
    public bool GpuAvailable { get; internal set; }

    /// <summary>The frame the GPU values come from (null until the first results arrive).</summary>
    public long? GpuFrame { get; internal set; }

    /// <summary>The GPU milliseconds of all marked passes of that frame, added together (null: not available, or no results yet). Work outside the marked passes is not in it.</summary>
    public double? GpuTotalMilliseconds { get; internal set; }

    /// <summary>The mean of <see cref="GpuTotalMilliseconds" /> over the recent measured frames.</summary>
    public double? GpuTotalMillisecondsSmoothed { get; internal set; }

    /// <summary>Each marked pass of that frame, in the order the passes were marked (empty when not available or before the first results).</summary>
    public IReadOnlyList<PassTiming> Passes { get; internal set; } = Array.Empty<PassTiming>();

    /// <summary>The counts the application put beside the timings with <see cref="FrameTimer.SetCount" /> in the last frame, in the order they were set.</summary>
    public IReadOnlyList<KeyValuePair<string, long>> Counts { get; internal set; } = Array.Empty<KeyValuePair<string, long>>();

    /// <summary>
    /// One line for an overlay: <c>cpu 1.20 ms (1.15) | gpu 2.40 ms (2.35): scene 2.00, bloom 0.40 | draw calls 12</c>
    /// (the passes' smoothed values), <c>gpu n/a</c> when not available, <c>gpu ...</c> before the first results.
    /// </summary>
    /// <returns>The line.</returns>
    public override string ToString()
    {
        CultureInfo invariant = CultureInfo.InvariantCulture;
        StringBuilder line = new StringBuilder(96);
        line.Append("cpu ").Append(CpuMilliseconds.ToString("F2", invariant)).Append(" ms (").Append(CpuMillisecondsSmoothed.ToString("F2", invariant)).Append(')');
        if (!GpuAvailable)
        {
            line.Append(" | gpu n/a");
        }
        else if (GpuTotalMilliseconds.HasValue && GpuTotalMillisecondsSmoothed.HasValue)
        {
            line.Append(" | gpu ").Append(GpuTotalMilliseconds.Value.ToString("F2", invariant)).Append(" ms (").Append(GpuTotalMillisecondsSmoothed.Value.ToString("F2", invariant)).Append(')');
            for (int index = 0; index < Passes.Count; index++)
            {
                line.Append(index == 0 ? ": " : ", ").Append(Passes[index].Name).Append(' ').Append(Passes[index].GpuMillisecondsSmoothed.ToString("F2", invariant));
            }
        }
        else
        {
            line.Append(" | gpu ...");
        }

        foreach (KeyValuePair<string, long> count in Counts) line.Append(" | ").Append(count.Key).Append(' ').Append(count.Value.ToString(invariant));
        return line.ToString();
    }
}

/// <summary>
/// FRAME TIMINGS an application asks for - CPU time for the frame, GPU time per marked pass and in total, smoothed values
/// of each, and the renderers' counts beside them. Made by <see cref="GraphicsContext.CreateFrameTimer" />; nothing is
/// measured unless an application creates one. Each frame:
/// <list type="number">
/// <item><see cref="BeginFrame" /> at the start of the frame's work - it also collects GPU results that have arrived;</item>
/// <item><see cref="Pass" /> for each pass to time on the GPU: put what it returns into the pass's
/// <see cref="RenderPassOptions.Timestamps" /> (or <see cref="ComputePassOptions.Timestamps" />); it returns empty
/// timestamps (<see cref="PassTimestamps.IsEmpty" />) when GPU timing is not available or the frame's slots are used up,
/// and the pass then simply goes untimed;</item>
/// <item>optionally <see cref="SetCount" /> for the renderers' counts (<see cref="ModelRenderer.LastDrawCallCount" />
/// ...), shown beside the timings;</item>
/// <item><see cref="EndFrame" /> after the last timed pass, outside any pass, on the same frame - then submit the frame
/// before the next BeginFrame.</item>
/// </list>
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Timings" /> reads CPU milliseconds for the frame (BeginFrame to EndFrame, by
/// <see cref="Stopwatch" />), GPU milliseconds per marked pass and in total, and a mean of each over
/// <see cref="FrameTimerOptions.SmoothingFrames" /> recent frames.
/// </para>
/// <para>
/// NOTHING BLOCKS: unlike <see cref="GpuTimer" /> (whose reads wait for the GPU), each frame's results are copied into
/// one of a small ring of read-back buffers, mapped asynchronously at the next BeginFrame (after the frame was
/// submitted) and read at a later BeginFrame once mapped. GPU TIMES THEREFORE ARRIVE A FEW FRAMES LATE. A frame that finds
/// every read-back buffer still busy is not measured on the GPU (its CPU time is).
/// </para>
/// <para>
/// GPU TIME NEEDS <see cref="FeatureName.TimestampQuery" /> (ask for it in <see cref="GraphicsContextOptions" />). Where it
/// is missing the GPU values are null ("not available"), the CPU values still work, the summary line says
/// <c>gpu n/a</c>, and nothing is an error. Results that a lost device takes with it never arrive, without an error
/// either. The model renderer's shadow passes and bloom's own passes cannot be marked one by one: they are not inside
/// the application's marked passes. Not thread-safe.
/// </para>
/// </remarks>
public sealed class FrameTimer : GraphicsResource
{
    /// <summary>The most passes a frame may mark (the query-set limit, two queries per pass).</summary>
    public const int MaxPasses = GraphicsContext.MaxQueriesPerSet / 2;

    /// <summary>How many frames' GPU results may be on their way back at once.</summary>
    private const int ReadbackBuffers = 4;

    private readonly GpuQuerySet querySet;
    private readonly GpuBuffer resolveBuffer;
    private readonly Readback[] readbacks;
    private readonly ulong[] ticks;
    private readonly double periodNanoseconds;
    private readonly int smoothingFrames;
    private readonly List<string> frameNames = new List<string>();
    private readonly List<KeyValuePair<string, long>> frameCounts = new List<KeyValuePair<string, long>>();
    private readonly RollingMean cpu;
    private readonly RollingMean gpuTotal;
    private readonly Dictionary<string, RollingMean> gpuPasses = new Dictionary<string, RollingMean>(StringComparer.Ordinal);
    private long frameStarted = -1;

    internal FrameTimer(GraphicsContext context, FrameTimerOptions options)
        : base(context, options?.Label ?? "frame timer")
    {
        options ??= new FrameTimerOptions();
        CheckMaxPasses(options.MaxPasses);
        PassCapacity = options.MaxPasses;
        smoothingFrames = Math.Max(1, options.SmoothingFrames);
        cpu = new RollingMean(smoothingFrames);
        gpuTotal = new RollingMean(smoothingFrames);
        Timings = new FrameTimings();
        if (!context.HasFeature(FeatureName.TimestampQuery)) return;
        string label = options.Label ?? "frame timer";
        ulong size = (ulong)options.MaxPasses * 16;
        try
        {
            querySet = context.CreateTimestampQuerySet(options.MaxPasses * 2, label);
            resolveBuffer = context.CreateBuffer(size, BufferUsage.QueryResolve | BufferUsage.CopySrc, label);
            readbacks = new Readback[ReadbackBuffers];
            for (int index = 0; index < ReadbackBuffers; index++) readbacks[index] = new Readback(context.CreateBuffer(size, BufferUsage.MapRead | BufferUsage.CopyDst, label));
        }
        catch
        {
            ReleaseNative();
            throw;
        }

        ticks = new ulong[options.MaxPasses * 2];
        periodNanoseconds = context.TimestampPeriod;
        Timings.GpuAvailable = true;
    }

    /// <summary>True when GPU time can be measured (the device has <see cref="FeatureName.TimestampQuery" />).</summary>
    public bool GpuAvailable => querySet != null;

    /// <summary>The most passes one frame can mark (<see cref="FrameTimerOptions.MaxPasses" />).</summary>
    public int PassCapacity { get; }

    /// <summary>What has been measured so far (the same object, updated by <see cref="EndFrame" /> and <see cref="BeginFrame" />).</summary>
    public FrameTimings Timings { get; }

    /// <summary>
    /// Marks the start of a frame (the CPU clock starts) and collects the GPU results that have arrived since the last
    /// call. Call it once per frame, before the frame's work. Never waits for the GPU.
    /// </summary>
    public void BeginFrame()
    {
        ThrowIfDisposed();
        Collect();
        frameNames.Clear();
        frameCounts.Clear();
        frameStarted = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// The timestamps that time the next pass under <paramref name="name" /> (put them into the pass's options), or
    /// EMPTY timestamps (<see cref="PassTimestamps.IsEmpty" />; the pass goes untimed) when GPU time is not available, the
    /// frame has used its <see cref="PassCapacity" />, or <see cref="BeginFrame" /> was not called.
    /// </summary>
    /// <param name="name">The pass's name in the timings.</param>
    /// <returns>The timestamps.</returns>
    public PassTimestamps Pass(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        ThrowIfDisposed();
        if (querySet == null || frameStarted < 0) return default;
        int slot = frameNames.Count;
        if (slot >= PassCapacity) return default;
        frameNames.Add(name);
        return new PassTimestamps(querySet, (uint)(slot * 2), (uint)(slot * 2) + 1);
    }

    /// <summary>Puts a count beside this frame's timings (draw calls, instances, culled ...); setting the same name again in the frame replaces its value.</summary>
    /// <param name="name">The count's name.</param>
    /// <param name="value">The value.</param>
    public void SetCount(string name, long value)
    {
        ArgumentNullException.ThrowIfNull(name);
        for (int index = 0; index < frameCounts.Count; index++)
        {
            if (frameCounts[index].Key == name)
            {
                frameCounts[index] = new KeyValuePair<string, long>(name, value);
                return;
            }
        }

        frameCounts.Add(new KeyValuePair<string, long>(name, value));
    }

    /// <summary>
    /// Marks the end of the frame (the CPU time is taken) and records the resolve of the frame's GPU timestamps into
    /// <paramref name="frame" /> - after the last timed pass, outside any pass, on the frame whose passes were timed.
    /// Submit the frame before the next <see cref="BeginFrame" />. Without a BeginFrame before it, it does nothing.
    /// </summary>
    /// <param name="frame">The frame whose passes were timed.</param>
    public void EndFrame(GraphicsFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ThrowIfDisposed();
        if (frameStarted < 0) return;
        double cpuMilliseconds = Math.Max(0.0, Stopwatch.GetElapsedTime(frameStarted).TotalMilliseconds);
        frameStarted = -1;
        Timings.Frame++;
        Timings.CpuMilliseconds = cpuMilliseconds;
        Timings.CpuMillisecondsSmoothed = cpu.Push(cpuMilliseconds);
        Timings.Counts = frameCounts.ToArray();
        int used = frameNames.Count;
        if (querySet == null || used == 0) return;
        Readback free = null;
        foreach (Readback readback in readbacks)
        {
            if (readback.State == ReadbackState.Free)
            {
                free = readback;
                break;
            }
        }

        if (free == null) return;
        frame.ResolveQuerySet(querySet, 0, (uint)(used * 2), resolveBuffer);
        frame.CopyBuffer(resolveBuffer, 0, free.Buffer, 0, (ulong)used * 16);
        free.Frame = Timings.Frame;
        free.Names.Clear();
        free.Names.AddRange(frameNames);
        frameNames.Clear();
        free.State = ReadbackState.Copied;
    }

    /// <summary>The GPU milliseconds of timestamp pairs (begin, end): end minus begin times the period; 0 for a pair that was not written or runs backwards (the same arithmetic as <see cref="GpuTimer" />).</summary>
    /// <param name="pairs">The ticks, two per pass.</param>
    /// <param name="periodNanoseconds">Nanoseconds per tick.</param>
    /// <param name="milliseconds">One value per pair.</param>
    internal static void MillisecondsFromTicks(ReadOnlySpan<ulong> pairs, double periodNanoseconds, Span<double> milliseconds)
    {
        for (int pass = 0; pass < milliseconds.Length && (pass * 2) + 1 < pairs.Length; pass++)
        {
            ulong start = pairs[pass * 2];
            ulong end = pairs[(pass * 2) + 1];
            milliseconds[pass] = start != 0 && end > start ? (end - start) * periodNanoseconds / 1_000_000.0 : 0.0;
        }
    }

    /// <summary>The passes of one frame with the same name added together, in the order of first marking.</summary>
    /// <param name="passes">The passes.</param>
    /// <returns>The sums.</returns>
    internal static List<KeyValuePair<string, double>> SumByName(IReadOnlyList<KeyValuePair<string, double>> passes)
    {
        List<KeyValuePair<string, double>> summed = new List<KeyValuePair<string, double>>();
        foreach (KeyValuePair<string, double> pass in passes)
        {
            int at = summed.FindIndex(kept => kept.Key == pass.Key);
            if (at >= 0) summed[at] = new KeyValuePair<string, double>(pass.Key, summed[at].Value + pass.Value);
            else summed.Add(pass);
        }

        return summed;
    }

    /// <summary>The check of <see cref="FrameTimerOptions.MaxPasses" />.</summary>
    /// <param name="maxPasses">The value.</param>
    /// <exception cref="ArgumentOutOfRangeException">Outside 1 to <see cref="MaxPasses" />.</exception>
    internal static void CheckMaxPasses(int maxPasses)
    {
        if (maxPasses < 1 || maxPasses > MaxPasses) throw new ArgumentOutOfRangeException(nameof(maxPasses), "A frame timer marks 1 to " + MaxPasses + " passes per frame; FrameTimerOptions.MaxPasses is " + maxPasses + ".");
    }

    private protected override void ReleaseNative()
    {
        if (readbacks != null)
        {
            foreach (Readback readback in readbacks) readback?.Buffer.Dispose();
        }

        resolveBuffer?.Dispose();
        querySet?.Dispose();
    }

    /// <summary>Reads the results that are mapped, frees their buffers, and starts the maps of the buffers earlier frames copied into (those frames have been submitted by now).</summary>
    private void Collect()
    {
        if (querySet == null) return;
        List<(long Frame, KeyValuePair<string, double>[] Passes)> arrived = null;
        foreach (Readback readback in readbacks)
        {
            switch (readback.State)
            {
                case ReadbackState.Mapping when readback.Mapping.IsCompleted:
                    int count = readback.Names.Count;
                    if (readback.Mapping.IsCompletedSuccessfully && readback.Buffer.MapState == BufferMapState.Mapped && TryReadTicks(readback.Buffer, count))
                    {
                        double[] milliseconds = new double[count];
                        MillisecondsFromTicks(ticks.AsSpan(0, count * 2), periodNanoseconds, milliseconds);
                        KeyValuePair<string, double>[] passes = new KeyValuePair<string, double>[count];
                        for (int index = 0; index < count; index++) passes[index] = new KeyValuePair<string, double>(readback.Names[index], milliseconds[index]);
                        arrived ??= new List<(long, KeyValuePair<string, double>[])>();
                        arrived.Add((readback.Frame, passes));
                    }

                    readback.Buffer.Unmap();
                    _ = readback.Mapping.Exception;
                    readback.Mapping = null;
                    readback.Names.Clear();
                    readback.State = ReadbackState.Free;
                    break;
                case ReadbackState.Copied:
                    readback.State = ReadbackState.Mapping;
                    readback.Mapping = readback.Buffer.MapAsync(MapMode.Read, 0, (ulong)readback.Names.Count * 16);
                    break;
            }
        }

        if (arrived == null) return;
        arrived.Sort((a, b) => a.Frame.CompareTo(b.Frame));
        foreach ((long frame, KeyValuePair<string, double>[] passes) in arrived) ApplyGpu(frame, passes);
    }

    // False when the mapped results are gone with a lost device: a timer then has no GPU times, which is not an error.
    private bool TryReadTicks(GpuBuffer buffer, int passes)
    {
        try
        {
            buffer.ReadMapped<ulong>(ticks.AsSpan(0, passes * 2), 0);
            return true;
        }
        catch (GraphicsException)
        {
            return false;
        }
    }

    /// <summary>Takes one frame's GPU results into the timings and the smoothed values.</summary>
    private void ApplyGpu(long frame, KeyValuePair<string, double>[] passes)
    {
        List<KeyValuePair<string, double>> summed = SumByName(passes);
        double total = 0;
        foreach (KeyValuePair<string, double> pass in summed) total += pass.Value;
        Timings.GpuFrame = frame;
        Timings.GpuTotalMilliseconds = total;
        Timings.GpuTotalMillisecondsSmoothed = gpuTotal.Push(total);
        List<string> gone = null;
        foreach (string name in gpuPasses.Keys)
        {
            if (summed.FindIndex(kept => kept.Key == name) < 0) (gone ??= new List<string>()).Add(name);
        }

        if (gone != null)
        {
            foreach (string name in gone) gpuPasses.Remove(name);
        }

        PassTiming[] timings = new PassTiming[summed.Count];
        for (int index = 0; index < summed.Count; index++)
        {
            if (!gpuPasses.TryGetValue(summed[index].Key, out RollingMean mean))
            {
                mean = new RollingMean(smoothingFrames);
                gpuPasses[summed[index].Key] = mean;
            }

            timings[index] = new PassTiming(summed[index].Key, summed[index].Value, mean.Push(summed[index].Value));
        }

        Timings.Passes = timings;
    }

    private enum ReadbackState
    {
        Free,
        Copied,
        Mapping,
    }

    /// <summary>One read-back buffer and what it holds.</summary>
    private sealed class Readback
    {
        public Readback(GpuBuffer buffer)
        {
            Buffer = buffer;
        }

        public GpuBuffer Buffer { get; }

        public ReadbackState State { get; set; }

        public Task Mapping { get; set; }

        public long Frame { get; set; }

        public List<string> Names { get; } = new List<string>();
    }
}

/// <summary>The mean of the last values of a window.</summary>
internal sealed class RollingMean
{
    private readonly int window;
    private readonly Queue<double> values;
    private double sum;
    private long pushes;

    /// <summary>An empty mean over <paramref name="window" /> values (at least 1).</summary>
    /// <param name="window">The window.</param>
    public RollingMean(int window)
    {
        this.window = Math.Max(1, window);
        values = new Queue<double>(this.window);
    }

    /// <summary>The mean of the values in the window (0 when empty).</summary>
    public double Mean => values.Count == 0 ? 0.0 : sum / values.Count;

    /// <summary>Adds a value (dropping the oldest when the window is full) and returns the new mean.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The mean.</returns>
    public double Push(double value)
    {
        if (values.Count == window) sum -= values.Dequeue();
        values.Enqueue(value);
        sum += value;

        // Summing again once per window keeps the running sum's rounding from drifting.
        pushes++;
        if (pushes % window == 0)
        {
            sum = 0;
            foreach (double kept in values) sum += kept;
        }

        return Mean;
    }
}
