namespace Linkuity.Core.Models;

public sealed record IncrementalIngestResult(
    int RecordsAdded,
    int AutoMatches,
    int ReviewTasks,
    int SingletonClusters,
    int GoldenRecordVersionsCreated,
    int RecordsCorrected = 0,

    /// <summary>
    /// F56. How many clusters this ingest materialized that hold more than one populated
    /// value in a field declared exclusive -- meaning they contain records that are, by the
    /// customer's own declaration, different entities.
    ///
    /// Reported here rather than only persisted because nothing in the product reads the
    /// violations table: a violation nobody is told about is a violation nobody acts on. The
    /// count rides back on the ingest that created the problem, which is the moment the
    /// operator is already paying attention.
    ///
    /// What it does NOT promise is a repair, and an earlier version of this comment said it
    /// did ("fix the records, ingest again, watch it reach zero"). F25, F26 and F50 do not
    /// exist, so nothing can split a grouping from inside the product -- and correcting the
    /// offending record in place does not undo the merge either. The correction detaches that
    /// record, but the survivors, which are the two records actually contradicting each other,
    /// are written back under the same cluster id and nothing re-resolves them; the corrected
    /// record then rejoins, and the violation is reported a second time. Only deleting every
    /// member and ingesting afresh rebuilds the grouping correctly, at the cost of the
    /// cluster's id, its golden record and its version lineage.
    ///
    /// Optional and last, so every existing caller compiles unchanged.
    /// </summary>
    int ExclusivityViolations = 0);
