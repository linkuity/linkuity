using Linkuity.Core.Models;

namespace Linkuity.Mdm.Resolution;

// Targeted writes the store applies (all bounded by candidate/cluster fan-out + batch size).
public sealed class MutationSet
{
    public List<EntityRecord> RecordsToInsert { get; } = [];

    // Upsert by Id — distinct from RecordsToInsert, which assumes the Id is always new. Used to
    // write back a record whose SupersededAt (F6 correction) or DeletedAt (F6 deletion) just got
    // set, never for a brand-new one.
    public List<EntityRecord> RecordsToUpdate { get; } = [];

    public List<MatchEdge> EdgesToInsert { get; } = [];
    public List<Cluster> ClustersToUpsert { get; } = [];                 // keyed by Id (new, replaced, tombstoned)
    public List<Guid> GoldenRecordClusterIdsToClear { get; } = [];       // loser clusters whose golden is removed
    public List<GoldenRecord> GoldenRecordsToUpsert { get; } = [];       // keyed by Id
    public List<GoldenRecordVersion> VersionsToInsert { get; } = [];
    public List<ReviewTask> ReviewTasksToInsert { get; } = [];
    public List<ClusterMergeEvent> MergeEventsToInsert { get; } = [];

    // A component the merge policy refused. The audit trail for why a cluster did not form (or
    // did not survive re-evaluation) — see ClusterDissolutionEvent.
    public List<ClusterDissolutionEvent> DissolutionEventsToInsert { get; } = [];

    // F56. Clusters that hold more than one populated value in a field declared exclusive.
    // Distinct from DissolutionEventsToInsert: these clusters were NOT dissolved -- they
    // still exist and are still published. There is no correct edge to drop, so the outcome
    // is a record rather than an action.
    public List<ClusterExclusivityViolation> ExclusivityViolationsToInsert { get; } = [];
    public List<RecordCorrectedEvent> CorrectionEventsToInsert { get; } = [];
    public List<RecordDeletedEvent> DeletionEventsToInsert { get; } = [];
}
