using Linkuity.Core.Models;
using Linkuity.Matching;
using Linkuity.Matching.Clustering;
using Linkuity.Matching.Profiles;
using Linkuity.Mdm.Resolution;

namespace Linkuity.Mdm.Tests;

/// <summary>
/// F56 stage 2, wired into the durable path. The pair veto stops a pair; a record with no
/// value for the exclusive field can still bridge two records that contradict, because it
/// agrees with everyone. This asserts that such a cluster is materialized (it is not
/// dissolved — there is no correct edge to drop) and that a violation is recorded against
/// it.
///
/// The fixture is the bridge in its smallest form. All three records agree on the name, so
/// every pair is a candidate; a and c carry conflicting national_ids, b carries none:
///
///     a (AB111) ──ok── b (blank) ──ok── c (ZZ999)
///     a ──────────── vetoed ──────────── c
/// </summary>
public class IncrementalResolverExclusivityTests
{
    private static readonly Guid ProjectId = Guid.NewGuid();
    private static readonly Guid SourceId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private static MatchingProfile Profile(bool exclusive) => new()
    {
        ContentType = "person",
        Fields =
        [
            new ProfileField
            {
                Name = "full_name",
                SemanticType = SemanticFieldType.FullName,
                Roles = FieldRole.Matchable | FieldRole.Blocking | FieldRole.Identifier,
                SimilarityEvaluator = "exact",
                Weight = 4.0
            },
            new ProfileField
            {
                Name = "national_id",
                SemanticType = SemanticFieldType.SourceIdentifier,
                Roles = FieldRole.Matchable | (exclusive ? FieldRole.Exclusive : FieldRole.None),
                SimilarityEvaluator = "exact",
                Weight = 1.0
            }
        ],
        NormalizationStrategy = "identity",
        BlockingStrategies = ["exact-value"],
        CandidateRetrievalStrategy = "linear",
        SimilarityStrategy = "field-weighted",
        ScoringStrategy = "identifier-weighted",
        DecisionStrategy = "threshold",
        ClusteringStrategy = "union-find",
        AutoMatchThreshold = 0.90,
        ReviewThreshold = 0.75
    };

    private static EntityRecord Record(string id, string? nationalId, Guid batchId)
    {
        var fields = new Dictionary<string, string> { ["full_name"] = "Jane Smith" };
        if (nationalId is not null) fields["national_id"] = nationalId;

        return new EntityRecord
        {
            Id = Guid.NewGuid(),
            ProjectId = ProjectId,
            SourceId = SourceId,
            IngestBatchId = batchId,
            SourceRecordId = id,
            Fields = fields,
            BlockingKeys = ["name:janesmith"],
            CreatedAt = Now
        };
    }

    private static (IncrementalIngestResult Result, MutationSet Mutations) Resolve(
        IReadOnlyList<EntityRecord> incoming, InMemoryResolutionContext context, Guid batchId, bool exclusive)
    {
        var profile = Profile(exclusive);
        var request = new IncrementalIngestRequest(
            ProjectId, SourceId, batchId, incoming,
            AutoMatchThreshold: profile.AutoMatchThreshold, ReviewThreshold: profile.ReviewThreshold);
        var project = new Project { Id = ProjectId, Name = "MDM", ContentType = "person", CreatedAt = Now };
        var (result, mutations) = new IncrementalResolver(
                MatchingDefaults.CreateEngine(), hasIndex: false, new CohesionClusterMergePolicy())
            .Resolve(request, project, profile, incoming, context, Now);
        context.ApplyMutations(mutations);
        return (result, mutations);
    }

    /// <summary>
    /// Mirrors FileMetadataStore's ingest sequence (source :280-288): classify and detach
    /// corrections first, apply those mutations, then resolve what remains. <see cref="Resolve"/>
    /// above skips that step, which is why every other test in this file exercises new records
    /// only. A correction is simply an incoming record carrying an already-present
    /// SourceRecordId, so the fixture's Record("b", ...) becomes one on a second call.
    /// </summary>
    private static (IncrementalIngestResult Result, MutationSet Mutations, MutationSet Corrections)
        IngestWithCorrections(
        IReadOnlyList<EntityRecord> incoming, InMemoryResolutionContext context, Guid batchId)
    {
        var profile = Profile(exclusive: true);
        var project = new Project { Id = ProjectId, Name = "MDM", ContentType = "person", CreatedAt = Now };
        var resolver = new IncrementalResolver(
            MatchingDefaults.CreateEngine(), hasIndex: false, new CohesionClusterMergePolicy());

        var (toResolve, correctionMutations) =
            resolver.ClassifyAndDetachCorrections(project, profile, incoming, context, Now);
        context.ApplyMutations(correctionMutations);

        var request = new IncrementalIngestRequest(
            ProjectId, SourceId, batchId, toResolve,
            AutoMatchThreshold: profile.AutoMatchThreshold, ReviewThreshold: profile.ReviewThreshold);
        var (result, mutations) = resolver.Resolve(request, project, profile, toResolve, context, Now);
        context.ApplyMutations(mutations);
        return (result, mutations, correctionMutations);
    }

    private static bool IsActiveMultiMember(Cluster c) => c.Status != "merged" && c.MemberEntityRecordIds.Count > 1;

    // ── the bridge ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Establishes the fixture actually bridges. Without the role all three merge, which is
    /// what makes the violation case meaningful rather than a pair that never merged anyway.
    /// </summary>
    [Fact]
    public void WithoutTheRole_AllThreeMergeAndNothingIsReported()
    {
        var batch = Guid.NewGuid();
        var (_, mutations) = Resolve(
            [Record("a", "AB111", batch), Record("b", null, batch), Record("c", "ZZ999", batch)],
            new InMemoryResolutionContext(), batch, exclusive: false);

        var cluster = Assert.Single(mutations.ClustersToUpsert, IsActiveMultiMember);
        Assert.Equal(3, cluster.MemberEntityRecordIds.Count);
        Assert.Empty(mutations.ExclusivityViolationsToInsert);
    }

    /// <summary>
    /// The requirement. The cluster still forms — it is reported, not dissolved, because
    /// every edge in the chain is individually legitimate and equally supported, so there is
    /// no correct one to drop and choosing would depend on processing order.
    /// </summary>
    [Fact]
    public void TheBridgedClusterFormsAndIsReported()
    {
        var batch = Guid.NewGuid();
        var (_, mutations) = Resolve(
            [Record("a", "AB111", batch), Record("b", null, batch), Record("c", "ZZ999", batch)],
            new InMemoryResolutionContext(), batch, exclusive: true);

        var cluster = Assert.Single(mutations.ClustersToUpsert, IsActiveMultiMember);
        Assert.Equal(3, cluster.MemberEntityRecordIds.Count);

        var violation = Assert.Single(mutations.ExclusivityViolationsToInsert);
        Assert.Equal("national_id", violation.FieldName);
        Assert.Equal(cluster.Id, violation.ClusterId);
        Assert.Equal(ProjectId, violation.ProjectId);
        Assert.Equal(batch, violation.IngestBatchId);
        Assert.Equal(3, violation.MemberEntityRecordIds.Count);
    }

    // ── it does not fire when it should not ─────────────────────────────────────

    [Fact]
    public void AConsistentClusterReportsNothing()
    {
        var batch = Guid.NewGuid();
        var (_, mutations) = Resolve(
            [Record("a", "AB111", batch), Record("b", null, batch), Record("c", "AB111", batch)],
            new InMemoryResolutionContext(), batch, exclusive: true);

        Assert.Single(mutations.ClustersToUpsert, IsActiveMultiMember);
        Assert.Empty(mutations.ExclusivityViolationsToInsert);
    }

    /// <summary>
    /// Without a bridge the pair veto is airtight: a and c never merge, so two clusters form
    /// and neither is inconsistent. This is the case that needs no report.
    /// </summary>
    [Fact]
    public void WithoutABridge_ThePairVetoKeepsThemApartWithNoViolation()
    {
        var batch = Guid.NewGuid();
        var (_, mutations) = Resolve(
            [Record("a", "AB111", batch), Record("c", "ZZ999", batch)],
            new InMemoryResolutionContext(), batch, exclusive: true);

        Assert.DoesNotContain(mutations.ClustersToUpsert, IsActiveMultiMember);
        Assert.Empty(mutations.ExclusivityViolationsToInsert);
    }

    // ── the count reaches the caller ────────────────────────────────────────────

    /// <summary>
    /// Persisting a violation is not enough on its own: nothing reads that table through the
    /// product, so a violation nobody is told about is a violation nobody acts on. The count
    /// rides back on the ingest that created the problem, which is the moment the operator is
    /// already looking.
    /// </summary>
    [Fact]
    public void TheIngestResultCountsTheViolations()
    {
        var batch = Guid.NewGuid();
        var (result, _) = Resolve(
            [Record("a", "AB111", batch), Record("b", null, batch), Record("c", "ZZ999", batch)],
            new InMemoryResolutionContext(), batch, exclusive: true);

        Assert.Equal(1, result.ExclusivityViolations);
    }

    [Fact]
    public void AConsistentIngestCountsZero()
    {
        var batch = Guid.NewGuid();
        var (result, _) = Resolve(
            [Record("a", "AB111", batch), Record("b", null, batch), Record("c", "AB111", batch)],
            new InMemoryResolutionContext(), batch, exclusive: true);

        Assert.Equal(0, result.ExclusivityViolations);
    }

    // ── what correcting the data actually does ──────────────────────────────────

    /// <summary>
    /// F25, F26 and F50 are all unimplemented: there is no way to split a cluster, reverse a
    /// merge, or record a reviewer's decision. So the only repair available is to correct the
    /// source data and ingest again -- which is why this path is load-bearing rather than
    /// incidental.
    ///
    /// Case 1: the bridging record was simply missing its value. Supplying it makes the pair
    /// veto airtight -- the bridge disappears, the records resolve along the real boundary,
    /// and nothing is reported.
    ///
    /// Precisely what this proves, so it is not read as more: corrected source data ingested
    /// into a FRESH store yields the right answer with no violation. That is a real workflow
    /// (reload a corpus from corrected source) but it is NOT the one an operator reaches for,
    /// which is correcting the offending record in place. That case goes through the
    /// record-correction path and does NOT work -- see
    /// <see cref="CorrectingTheBridgingRecordInPlace_LeavesTheViolatingClusterIntact"/>, which
    /// pins the actual behaviour and explains why. This test was originally named as though it
    /// covered that case; it never did.
    /// </summary>
    [Fact]
    public void CorrectedSourceIngestedIntoAFreshStore_ResolvesCorrectlyWithNoViolation()
    {
        var context = new InMemoryResolutionContext();

        var batch1 = Guid.NewGuid();
        var (before, _) = Resolve(
            [Record("a", "AB111", batch1), Record("b", null, batch1), Record("c", "ZZ999", batch1)],
            context, batch1, exclusive: true);
        Assert.Equal(1, before.ExclusivityViolations);

        // Corrected source, loaded afresh: b actually belongs to the AB111 person. Note the NEW
        // context below -- this is a reload, not a correction against the store built above.
        var batch2 = Guid.NewGuid();
        var (after, mutations) = Resolve(
            [Record("a2", "AB111", batch2), Record("b2", "AB111", batch2), Record("c2", "ZZ999", batch2)],
            new InMemoryResolutionContext(), batch2, exclusive: true);

        Assert.Equal(0, after.ExclusivityViolations);
        Assert.Empty(mutations.ExclusivityViolationsToInsert);

        // Two clusters, split on the real boundary: {a2, b2} and {c2}.
        var multi = mutations.ClustersToUpsert.Where(IsActiveMultiMember).ToList();
        Assert.Single(multi);
        Assert.Equal(2, multi[0].MemberEntityRecordIds.Count);
    }

    /// <summary>
    /// Case 2: the value was a typo, not a genuinely different person. Correcting it merges
    /// all three, which is the opposite outcome from the same starting report -- and exactly
    /// why the engine must not resolve this on its own. It cannot tell these two cases apart;
    /// the person looking at the records can.
    /// </summary>
    [Fact]
    public void CorrectingATypo_MergesAllThreeWithNoViolation()
    {
        var batch = Guid.NewGuid();
        var (result, mutations) = Resolve(
            [Record("a", "AB111", batch), Record("b", null, batch), Record("c", "AB111", batch)],
            new InMemoryResolutionContext(), batch, exclusive: true);

        Assert.Equal(0, result.ExclusivityViolations);
        var cluster = Assert.Single(mutations.ClustersToUpsert, IsActiveMultiMember);
        Assert.Equal(3, cluster.MemberEntityRecordIds.Count);
    }

    /// <summary>
    /// CHARACTERIZATION -- this records what the system does today, and today it does the wrong
    /// thing. It is not a specification. When split becomes a first-class outcome (F25 / the
    /// rebuild's S3) this test SHOULD start failing, and that failure is the signal the gap
    /// closed; fix the test then, do not weaken it now.
    ///
    /// The operator sees the reported violation and does the obvious thing: correct the
    /// offending record in place -- same source record id, now carrying the right value. It
    /// does not work. The detach removes b from the cluster but writes the survivors (a and c,
    /// the two records that actually contradict) straight back under the same cluster id, and
    /// nothing re-resolves them. The corrected record then rejoins. Net effect: the same
    /// violating cluster, and a SECOND violation recorded against it.
    ///
    /// The pair veto cannot help here -- it suppresses candidate pairs, and a/c were merged in
    /// an earlier batch; union-find only ever grows. This generalizes beyond F56: it applies to
    /// any cluster whose justifying evidence a later correction removes -- a fixed typo, a
    /// withdrawn record, a corrected identifier. The merge outlives the reason for it.
    /// </summary>
    [Fact]
    public void CorrectingTheBridgingRecordInPlace_LeavesTheViolatingClusterIntact()
    {
        var context = new InMemoryResolutionContext();

        var batch1 = Guid.NewGuid();
        var (before, firstMutations) = Resolve(
            [Record("a", "AB111", batch1), Record("b", null, batch1), Record("c", "ZZ999", batch1)],
            context, batch1, exclusive: true);
        Assert.Equal(1, before.ExclusivityViolations);
        var originalClusterId = Assert.Single(firstMutations.ClustersToUpsert, IsActiveMultiMember).Id;

        // The operator corrects b IN PLACE against the existing store: same source record id.
        var batch2 = Guid.NewGuid();
        var (after, mutations, corrections) =
            IngestWithCorrections([Record("b", "AB111", batch2)], context, batch2);

        // Guard: this must be a genuine correction, not b arriving as a brand-new record. Without
        // this the assertions below would pass for the wrong reason -- a second, unrelated record
        // joining the cluster reports a violation too, and the test would prove nothing about the
        // correction path it exists to characterize.
        var correction = Assert.Single(corrections.CorrectionEventsToInsert);
        Assert.Equal(originalClusterId, correction.PreviousClusterId);

        // The violation is not cleared. It is reported a second time, against the same cluster.
        Assert.Equal(1, after.ExclusivityViolations);
        var violation = Assert.Single(mutations.ExclusivityViolationsToInsert);
        Assert.Equal(originalClusterId, violation.ClusterId);

        // And a and c remain merged under that same cluster id, which is the actual defect.
        var cluster = Assert.Single(mutations.ClustersToUpsert, IsActiveMultiMember);
        Assert.Equal(originalClusterId, cluster.Id);
    }

    // ── the member set is the CLUSTER's, not the component's ────────────────────

    /// <summary>
    /// The trap this test exists for. In a second batch the component contains only the
    /// incoming record, while the cluster it joins also holds members from the first batch.
    /// Checking `component` rather than the materialized cluster's members would see one
    /// record, find no conflict, and report nothing — silently missing the exact case F56
    /// was built for, since the conflict spans batches.
    /// </summary>
    [Fact]
    public void AConflictArrivingInALaterBatch_IsStillReported()
    {
        var context = new InMemoryResolutionContext();

        var batch1 = Guid.NewGuid();
        Resolve([Record("a", "AB111", batch1), Record("b", null, batch1)], context, batch1, exclusive: true);

        var batch2 = Guid.NewGuid();
        var (_, mutations) = Resolve([Record("c", "ZZ999", batch2)], context, batch2, exclusive: true);

        var violation = Assert.Single(mutations.ExclusivityViolationsToInsert);
        Assert.Equal("national_id", violation.FieldName);
        Assert.Equal(3, violation.MemberEntityRecordIds.Count);
    }
}
