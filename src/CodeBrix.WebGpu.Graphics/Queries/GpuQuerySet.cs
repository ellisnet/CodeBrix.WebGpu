using System;
using System.Collections.Generic;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// A set of GPU queries: occlusion (samples that passed the depth test), timestamp (GPU clock ticks) or pipeline
/// statistics (shader invocation counts). Write it from passes and frames, then
/// <see cref="GraphicsFrame.ResolveQuerySet" /> it into a buffer made by
/// <see cref="GraphicsContext.CreateQueryResolveBuffer" /> and read that. <see cref="GpuTimer" /> wraps the timestamp
/// case into milliseconds.
/// </summary>
public sealed class GpuQuerySet : GraphicsResource
{
    /// <summary>The query type value of pipeline-statistics sets (the engine's native query type).</summary>
    public const QueryType PipelineStatisticsType = (QueryType)NativeQueryType.PipelineStatistics;

    // For each query the resolve round it was last recorded in (GpuTimer counts rounds), 0 for never. Null for a wrapped
    // set: whoever owns it writes it unseen.
    private readonly long[] recorded;
    private QuerySet handle;
    private bool handleTaken;
    private long round = 1;

    internal GpuQuerySet(GraphicsContext context, QuerySet handle, QueryType type, int count, IReadOnlyList<PipelineStatisticName> statistics, bool isWrapped, string label)
        : base(context, label)
    {
        this.handle = handle;
        recorded = isWrapped ? null : new long[count];
        Type = type;
        Count = count;
        Statistics = statistics ?? Array.Empty<PipelineStatisticName>();
        IsWrapped = isWrapped;
    }

    /// <summary>
    /// The native query set. Owned by this object (for a wrapped one: this object's reference). Once it has been read,
    /// raw WebGPU calls may write queries the library does not see, so <see cref="GraphicsFrame.ResolveQuerySet" /> no
    /// longer looks for unwritten ones: write every query before you resolve it.
    /// </summary>
    public QuerySet Handle
    {
        get
        {
            handleTaken = true;
            return handle;
        }
    }

    /// <summary>The query type (<see cref="QueryType.Occlusion" />, <see cref="QueryType.Timestamp" /> or <see cref="PipelineStatisticsType" />).</summary>
    public QueryType Type { get; }

    /// <summary>True for a pipeline-statistics set.</summary>
    public bool IsPipelineStatistics => Type == PipelineStatisticsType;

    /// <summary>The number of queries.</summary>
    public int Count { get; }

    /// <summary>The statistics each pipeline-statistics query records, in result order (empty for other types and for wrapped sets).</summary>
    public IReadOnlyList<PipelineStatisticName> Statistics { get; }

    /// <summary>
    /// How many 64-bit values one query resolves to: one, or one per statistic for a pipeline-statistics set. The
    /// engine writes a set's statistics in ascending <see cref="PipelineStatisticName" /> order.
    /// </summary>
    public int ValuesPerQuery => IsPipelineStatistics ? Math.Max(1, Statistics.Count) : 1;

    /// <summary>The bytes all queries resolve to (<see cref="Count" /> x <see cref="ValuesPerQuery" /> x 8).</summary>
    public ulong ResolvedSize => (ulong)Count * (ulong)ValuesPerQuery * 8;

    /// <summary>True when the set belongs to another library and this object holds only its own reference.</summary>
    public bool IsWrapped { get; }

    /// <summary>The native query set, for the library's own calls (each records what it writes).</summary>
    internal QuerySet NativeHandle => handle;

    /// <summary>Notes that a frame writes a query.</summary>
    /// <param name="query">The query; one outside the set is ignored (WebGPU reports it).</param>
    /// <returns>True when nothing had written it before.</returns>
    internal bool Record(uint query)
    {
        if (recorded == null || query >= (uint)recorded.Length) return false;
        bool first = recorded[query] == 0;
        recorded[query] = round;
        return first;
    }

    /// <summary>Takes a <see cref="Record" /> back: the frame that would have written the query never ran.</summary>
    /// <param name="query">The query.</param>
    internal void Forget(uint query) => recorded[query] = 0;

    /// <summary>Whether the query has been written, as far as the library can know.</summary>
    /// <param name="query">The query.</param>
    /// <returns>False when nothing has ever written it.</returns>
    internal bool IsRecorded(uint query) => recorded == null || handleTaken || recorded[query] != 0;

    /// <summary>Whether the query has been written since the last <see cref="EndRound" />, as far as the library can know.</summary>
    /// <param name="query">The query.</param>
    /// <returns>False when nothing has written it in this round.</returns>
    internal bool IsRecordedInRound(uint query) => recorded == null || handleTaken || recorded[query] == round;

    /// <summary>Starts the next round (see <see cref="IsRecordedInRound" />).</summary>
    internal void EndRound() => round++;

    private protected override void ReleaseNative()
    {
        if (!handle.IsNull) Native.WebGpu.QuerySetRelease(handle);
        handle = QuerySet.Null;
    }
}
