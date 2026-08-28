using Linkuity.Cli;
using Linkuity.Core.Models;
using Linkuity.Matching;
using Linkuity.Matching.Profiles;
using Linkuity.Pipeline;

namespace Linkuity.Cli.Tests;

/// <summary>
/// F56. A violation the audit counts but never prints is not a report — the requirement is that
/// a grouping holding more than one populated value in an exclusive field "must be reported",
/// and the corpus audit's report is this text. Runs the real service rather than hand-building a
/// result, so the test breaks if the count stops being computed as well as if it stops being
/// rendered.
/// </summary>
public class CorpusAuditTextFormatterTests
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

    private static string Report(bool exclusive)
    {
        var records = new[] { Org("a", "AB111"), Org("b", null), Org("c", "ZZ999") };
        var truth = new Dictionary<string, string> { ["a"] = "e1", ["b"] = "e1", ["c"] = "e1" };
        var result = new CorpusAuditService(MatchingDefaults.CreateRegistry())
            .Audit(records, Profile(exclusive), truth);
        return CorpusAuditTextFormatter.Format(result, top: 5);
    }

    [Fact]
    public void AViolatingClusterIsPrinted()
    {
        Assert.Contains("exclusivity violations 1", Report(exclusive: true), StringComparison.Ordinal);
    }

    /// <summary>
    /// Printed unconditionally rather than only when non-zero. A line that appears only on
    /// failure teaches the reader nothing about whether the check ran at all, and the audit's
    /// other cluster figures are all unconditional.
    /// </summary>
    [Fact]
    public void ZeroIsPrintedToo()
    {
        Assert.Contains("exclusivity violations 0", Report(exclusive: false), StringComparison.Ordinal);
    }
}
