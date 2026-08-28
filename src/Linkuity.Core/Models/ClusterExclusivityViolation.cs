namespace Linkuity.Core.Models;

/// <summary>
/// F56. A record that a materialized cluster holds more than one populated value in a
/// field the customer declared exclusive — meaning it contains records that are, by that
/// declaration, different entities.
/// <para>
/// This is NOT a dissolution. The cluster still exists and is still published; see
/// <see cref="ClusterDissolutionEvent"/> for the opposite outcome, where a component was
/// refused and pulled apart. Conflating the two would corrupt the "why did cluster X
/// disappear" query that table exists to answer, because nothing disappeared here.
/// </para>
/// <para>
/// The cluster is reported rather than dissolved because there is no correct way to
/// dissolve it automatically. Such a cluster is always bridged by a record MISSING the
/// value — that is the only way transitive closure can span two values once the pair veto
/// is in place — and every edge in that chain is individually legitimate and equally
/// supported. Choosing one to drop would depend on processing order, which would cost
/// F6's order-independence guarantee, and would bake in "the declared value is always
/// right" when a typo is indistinguishable from a genuinely different value.
/// </para>
/// <para>
/// The fix is at the source — populate the missing value, or correct the mistyped one — but
/// applying it is not as simple as ingesting again, and an earlier version of this comment
/// said it was. With the field populated on every record the pair veto is airtight and the
/// bridge cannot form, so a FRESH ingest of corrected source does resolve correctly.
/// Correcting the record in place against a live store does not: the correction detaches
/// that record, the survivors — the two that actually contradict — are written back under
/// the same cluster id, nothing re-resolves them, and the corrected record then rejoins.
/// That leaves the same violating cluster and a second row here. Only deleting every member
/// and ingesting afresh rebuilds it, at the cost of the cluster's id, its golden record and
/// its version lineage.
/// </para>
/// <para>
/// So until F25 and F26 exist there is no in-product way to override a grouping, and this
/// row is a signal to go and fix data rather than a task queue — subject to what that fix
/// actually costs, above. Rows are append-only and nothing supersedes them: a cluster
/// reported once and touched again by a later ingest is reported again, so a count over
/// this table counts reports, not distinct violating clusters.
/// </para>
/// </summary>
public sealed class ClusterExclusivityViolation
{
    public required Guid Id { get; init; }
    public required Guid ProjectId { get; init; }

    /// <summary>The cluster still standing, not a former one. It was not dissolved.</summary>
    public required Guid ClusterId { get; init; }

    public required IReadOnlyList<Guid> MemberEntityRecordIds { get; init; }

    /// <summary>
    /// The profile field whose values conflict, in the spelling the profile declares.
    /// The conflicting VALUES are deliberately not recorded: they are customer data, and
    /// an audit row is not the place to copy it. The member ids are enough to find them.
    /// </summary>
    public required string FieldName { get; init; }

    // Deliberately no "number of distinct values". Counting them means building
    // equivalence classes over a relation that returns "not comparable" for an
    // unparseable value, which is real complexity for a number the member ids already
    // let anyone derive. What matters is that the cluster conflicts, and on which field.

    public required Guid IngestBatchId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}
