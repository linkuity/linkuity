using Linkuity.Core.Models;
using Linkuity.Matching.Profiles;
using Linkuity.Matching.Strategies;
using Linkuity.Matching.Strategies.Defaults;

namespace Linkuity.Matching.Tests;

/// <summary>
/// F56/F62. `numeric` is one of only three comparisons the loader permits on a field declared
/// Exclusive, and it decided equality by parsing to a double. A double carries about fifteen
/// significant digits, so two registration numbers longer than that differing only in their low
/// digits parsed to the SAME value and compared equal — silently suppressing the veto on exactly
/// the long identifiers it exists to protect, and defeating the grouping check too, which uses
/// the same evaluator.
///
/// requirements.md states this outright under F56 ("It is a defect to fix, not a property to
/// document") and again in F62's status. F62 is the general rule it breaks: normalization must
/// never silently discard what distinguishes two values.
///
/// What must NOT change: choosing `numeric` is the customer's way of saying the field is a
/// number, so `007` and `7` are the same value and leading zeros carry no meaning. F62 makes
/// that explicit — zeros are significant "unless a customer means otherwise by choosing a
/// numeric comparison for that field".
/// </summary>
public class NumericExclusivePrecisionTests
{
    private static readonly NumericSimilarityEvaluator Numeric = new();

    private static ProfileField Field(string name = "registration_number") => new()
    {
        Name = name,
        SemanticType = SemanticFieldType.SourceIdentifier,
        Roles = FieldRole.Matchable | FieldRole.Exclusive,
        SimilarityEvaluator = "numeric"
    };

    // ── the defect ──────────────────────────────────────────────────────────────

    /// <summary>
    /// The case the requirement names. These two parse to the same double; nothing downstream
    /// can recover the distinction once the evaluator has reported 1.0.
    /// </summary>
    [Theory]
    [InlineData("900000000000000001", "900000000000000002")]      // 18 digits
    [InlineData("12345678901234567890", "12345678901234567891")]  // 20 digits
    [InlineData("123456789012345678901234567890", "123456789012345678901234567891")] // 30 digits
    public void LongIdentifiersDifferingInTheirLowDigits_AreNotEqual(string left, string right)
    {
        var similarity = Numeric.Evaluate(left, right, Field());

        Assert.NotNull(similarity);
        Assert.True(similarity!.Value < 1.0,
            $"'{left}' vs '{right}' scored {similarity.Value:R}; anything >= 1.0 reads as 'the same value' and disarms the veto.");
    }

    // ── what must not change ────────────────────────────────────────────────────

    /// <summary>
    /// Declaring `numeric` IS the customer saying leading zeros carry no meaning here. Fixing
    /// the precision defect by comparing the written strings would break this, which is why the
    /// fix compares numeric values exactly rather than textually.
    /// </summary>
    [Theory]
    [InlineData("007", "7")]
    [InlineData("0000000000000000001", "1")]
    [InlineData("+7", "7")]
    [InlineData("1.50", "1.5")]
    [InlineData("900000000000000001", "900000000000000001")]
    public void ValuesThatAreTheSameNumber_StillCompareEqual(string left, string right)
    {
        Assert.Equal(1.0, Numeric.Evaluate(left, right, Field())!.Value);
    }

    [Fact]
    public void UnparseableIsStillNonComparable()
    {
        Assert.Null(Numeric.Evaluate("abc", "900000000000000001", Field()));
        Assert.Null(Numeric.Evaluate("NaN", "1", Field()));
        Assert.Null(Numeric.Evaluate("Infinity", "1", Field()));
    }

    // ── the veto, end to end ────────────────────────────────────────────────────

    private static MatchingProfile Profile(bool exclusive) => new()
    {
        ContentType = "organization",
        Fields =
        [
            new ProfileField { Name = "organization_name", SemanticType = SemanticFieldType.OrganizationName, Roles = FieldRole.Matchable | FieldRole.Blocking | FieldRole.Identifier, SimilarityEvaluator = "exact", Weight = 3.0 },
            new ProfileField { Name = "registration_number", SemanticType = SemanticFieldType.SourceIdentifier, Roles = FieldRole.Matchable | (exclusive ? FieldRole.Exclusive : FieldRole.None), SimilarityEvaluator = "numeric", Weight = 1.0 }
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

    private static EntityRecord Record(string id, string registrationNumber) => new()
    {
        Id = Guid.NewGuid(), ProjectId = Guid.Empty, SourceId = Guid.Empty, IngestBatchId = Guid.Empty,
        SourceRecordId = id,
        Fields = new Dictionary<string, string>
        {
            ["organization_name"] = "ACME WIDGETS INC",
            ["registration_number"] = registrationNumber
        },
        CreatedAt = DateTimeOffset.UnixEpoch
    };

    /// <summary>
    /// Establishes the pair genuinely auto-merges without the role, so the refusal below is the
    /// veto doing something rather than a low score doing it.
    /// </summary>
    [Fact]
    public void WithoutTheRole_TwoLongIdentifiersAutoMerge()
    {
        var result = new MatchingEngine(MatchingDefaults.CreateRegistry())
            .Resolve(Record("a", "900000000000000001"), [Record("b", "900000000000000002")], Profile(exclusive: false));

        Assert.Equal(MatchDecision.AutoMatch, result.Decision);
    }

    /// <summary>The requirement: the veto must fire on two genuinely different registration numbers.</summary>
    [Fact]
    public void WithTheRole_TwoLongIdentifiersAreRefused()
    {
        var result = new MatchingEngine(MatchingDefaults.CreateRegistry())
            .Resolve(Record("a", "900000000000000001"), [Record("b", "900000000000000002")], Profile(exclusive: true));

        Assert.Empty(result.Candidates);
        Assert.NotEqual(MatchDecision.AutoMatch, result.Decision);
    }

    // ── the grouping half, which uses the same evaluator ────────────────────────

    /// <summary>
    /// The defect defeated both halves of F56, so both need covering: a grouping holding two
    /// long identifiers that differ must be reported, not read as holding one value.
    /// </summary>
    [Fact]
    public void AGroupingHoldingTwoLongIdentifiers_IsReported()
    {
        var members = new[] { Record("a", "900000000000000001"), Record("b", "900000000000000002") };

        var violations = ClusterExclusivityCheck.Violations(
            members, Profile(exclusive: true), MatchingDefaults.CreateRegistry().Evaluators);

        Assert.Equal("registration_number", Assert.Single(violations));
    }

    [Fact]
    public void AGroupingHoldingOneLongIdentifierTwice_IsNotReported()
    {
        var members = new[] { Record("a", "900000000000000001"), Record("b", "0900000000000000001") };

        var violations = ClusterExclusivityCheck.Violations(
            members, Profile(exclusive: true), MatchingDefaults.CreateRegistry().Evaluators);

        Assert.Empty(violations);
    }
}
