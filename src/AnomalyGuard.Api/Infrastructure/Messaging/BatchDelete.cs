using OpenTelemetry;

namespace AnomalyGuard.Api.Infrastructure.Messaging;

/// <summary>The loop both cleaners delete with; each gives only its own statement.</summary>
internal static class BatchDelete
{
    /// <summary>
    /// Runs <paramref name="deleteBatch"/> with <paramref name="batchSize"/> until a batch deletes fewer rows.
    /// </summary>
    /// <remarks>
    /// Each batch is a statement of its own, committed on its own. However much has piled up (the first run
    /// deletes everything older than the retention time), no statement grows with it: its locks, its WAL and
    /// its run time stay those of one batch, and the batches deleted before a failure or a shutdown stay
    /// deleted. The statement's cutoff must stay fixed for the whole run, so that newer rows do not keep the
    /// loop going. Housekeeping, not part of any request, so it is not traced.
    /// </remarks>
    /// <returns>How many rows were deleted.</returns>
    public static async Task<int> RunAsync(int batchSize, Func<int, Task<int>> deleteBatch)
    {
        // A batch of 0 would delete nothing, over and over.
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        using var untraced = SuppressInstrumentationScope.Begin();

        var total = 0;
        int deleted;
        do
        {
            deleted = await deleteBatch(batchSize);
            total += deleted;
        }
        while (deleted == batchSize);

        return total;
    }
}
