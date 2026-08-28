using Linkuity.Core.Models;
using Linkuity.Matching;
using Linkuity.Matching.Profiles;

namespace Linkuity.Pipeline.Tests;

/// <summary>
/// F56, the corpus-audit half. The audit is the falsifier run against GLEIF and SEC before a
/// matching change is trusted, so a profile change that starts bridging contradictory records
/// has to show up here rather than first on a customer's data.
///
/// The fixture is the bridge in its smallest form: three records agreeing on the name, so every
/// pair is a candidate; a and c carry conflicting registration numbers and b carries none, so
/// the pair veto refuses a-c directly while b bridges them into one cluster.
/// </summary>
public class CorpusAuditExclusivityTests
{
    private static MatchingProfile Profile(bool exclusive) => new()
    {
        ContentType = "organization",
        Fields =
        [
            new ProfileField
            {
                Name = "organization_name",
                SemanticType = SemanticFieldType.OrganizationName,
                Roles = FieldRole.Searchable | FieldRole.Matchable | FieldRole.Blocking,
                SimilarityEvaluator = "canonical-jaccard",
                Weight = 4.0
            },
            new ProfileField
            {
                Name = "registration_number",
                SemanticType = SemanticFieldType.SourceIdentifier,
                Roles = FieldRole.Matchable | (exclusive ? FieldRole.Exclusive : FieldRole.None),
                SimilarityEvaluator = "exact",
                Weight = 1.0
            }
        ],
        NormalizationStrategy = "identity",
        BlockingStrategies = ["fingerprint", "token", "acronym"],
        CandidateRetrievalStrategy = "linear",
        SimilarityStrategy = "field-weighted",
        ScoringStrategy = "identifier-weighted",
        DecisionStrategy = "threshold",
        ClusteringStrategy = "union-find",
        AutoMatchThreshold = 0.41,
        ReviewThreshold = 0.31,
        MaxBlockSize = 50
    };

    private static EntityRecord Org(string id, string? registrationNumber)
    {
        var fields = new Dictionary<string, string> { ["organization_name"] = "ACME WIDGETS INC" };
        if (registrationNumber is not null) fields["registration_number"] = registrationNumber;

        return new EntityRecord
        {
            Id = Guid.NewGuid(), ProjectId = Guid.Empty, SourceId = Guid.Empty, IngestBatchId = Guid.Empty,
            SourceRecordId = id,
            Fields = fields,
            CreatedAt = DateTimeOffset.UnixEpoch
        };
    }

    private static CorpusAuditResult Run(bool exclusive)
    {
        var records = new[] { Org("a", "AB111"), Org("b", null), Org("c", "ZZ999") };
        var truth = new Dictionary<string, string> { ["a"] = "e1", ["b"] = "e1", ["c"] = "e1" };
        return new CorpusAuditService(MatchingDefaults.CreateRegistry())
            .Audit(records, Profile(exclusive), truth);
    }

    /// <summary>
    /// Establishes the fixture actually bridges. Without the role all three merge into one
    /// cluster and nothing is counted, which is what makes the violation case below meaningful
    /// rather than a pair that never merged anyway.
    /// </summary>
    [Fact]
    public void WithoutTheRole_TheClusterFormsAndNothingIsCounted()
    {
        var result = Run(exclusive: false);

        Assert.Equal(1, result.ClusterSummary.GoldenRecordCount);
        Assert.Equal(3, result.ClusterSummary.LargestClusterSize);
        Assert.Equal(0, result.ClusterSummary.ExclusivityViolationCount);
    }

    /// <summary>
    /// The requirement. The cluster still forms — the check observes clustering rather than
    /// constraining it — and the audit counts it.
    /// </summary>
    [Fact]
    public void TheBridgedClusterIsCounted()
    {
        var result = Run(exclusive: true);

        Assert.Equal(3, result.ClusterSummary.LargestClusterSize);
        Assert.Equal(1, result.ClusterSummary.ExclusivityViolationCount);
    }

    /// <summary>
    /// A cluster whose members agree on the exclusive field is not a violation, and neither is
    /// one where only a single member populates it. Guards against a check that counts any
    /// cluster touching an exclusive field at all.
    /// </summary>
    [Fact]
    public void AConsistentClusterIsNotCounted()
    {
        var records = new[] { Org("a", "AB111"), Org("b", null), Org("c", "AB111") };
        var truth = new Dictionary<string, string> { ["a"] = "e1", ["b"] = "e1", ["c"] = "e1" };

        var result = new CorpusAuditService(MatchingDefaults.CreateRegistry())
            .Audit(records, Profile(exclusive: true), truth);

        Assert.Equal(3, result.ClusterSummary.LargestClusterSize);
        Assert.Equal(0, result.ClusterSummary.ExclusivityViolationCount);
    }
}
