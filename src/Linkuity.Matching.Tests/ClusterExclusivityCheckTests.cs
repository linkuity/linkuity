using Linkuity.Core.Models;
using Linkuity.Matching.Profiles;
using Linkuity.Matching.Strategies;

namespace Linkuity.Matching.Tests;

/// <summary>
/// F56 stage 2, the grouping-level half.
///
/// The pair veto stops a pair; groupings form by transitive closure, so the two must be
/// reconciled rather than assumed compatible. Where the exclusive field is populated on
/// both records of every accepted pair, the pair veto is sufficient on its own: every
/// surviving edge joins records holding EQUAL values, equality is transitive, and no
/// connected component can span two values. That is an exact property, not an estimate.
///
/// It weakens in one place and only one. A record MISSING the exclusive value carries no
/// constraint, so it can bridge two records that contradict: A joins C, C joins B, C has
/// no value, and A and B share a grouping although the engine vetoed that pair directly.
/// The hole is co-extensive with missingness in that field and nowhere else.
///
/// Hence this check, on the finished grouping. It introduces no number, chooses no edge
/// to drop, and observes clustering rather than constraining it — which is why it costs
/// F6's order-independence guarantee nothing. It reports; it does not dissolve.
/// </summary>
public class ClusterExclusivityCheckTests
{
    private static readonly IReadOnlyDictionary<string, ISimilarityEvaluator> Evaluators =
        MatchingDefaults.CreateRegistry().Evaluators;

    private static MatchingProfile Profile(string evaluator = "exact", IReadOnlyList<string>? nullEquivalents = null) =>
        DefaultMatchingProfileProvider.CreatePersonProfile() with
        {
            Fields =
            [
                new ProfileField { Name = "last_name", SemanticType = SemanticFieldType.LastName, Roles = FieldRole.Matchable, SimilarityEvaluator = "exact" },
                new ProfileField
                {
                    Name = "national_id",
                    SemanticType = SemanticFieldType.SourceIdentifier,
                    Roles = FieldRole.Matchable | FieldRole.Exclusive,
                    SimilarityEvaluator = evaluator,
                    NullEquivalents = nullEquivalents
                }
            ]
        };

    private static EntityRecord Record(string id, string? nationalId)
    {
        var fields = new Dictionary<string, string> { ["last_name"] = "Smith" };
        if (nationalId is not null) fields["national_id"] = nationalId;

        return new EntityRecord
        {
            Id = Guid.NewGuid(),
            ProjectId = Guid.Empty,
            SourceId = Guid.Empty,
            IngestBatchId = Guid.Empty,
            SourceRecordId = id,
            Fields = fields,
            CreatedAt = DateTimeOffset.UnixEpoch
        };
    }

    private static IReadOnlyList<string> Check(MatchingProfile profile, params EntityRecord[] members)
        => ClusterExclusivityCheck.Violations(members, profile, Evaluators);

    // ── clean groupings ─────────────────────────────────────────────────────────

    [Fact]
    public void AllMembersSharingOneValue_IsClean()
        => Assert.Empty(Check(Profile(), Record("a", "AB111111"), Record("b", "AB111111"), Record("c", "AB111111")));

    [Fact]
    public void ASingleMember_IsClean()
        => Assert.Empty(Check(Profile(), Record("a", "AB111111")));

    [Fact]
    public void AnEmptyGrouping_IsClean()
        => Assert.Empty(Check(Profile()));

    /// <summary>Absence is not a second value. A grouping nobody populated is consistent.</summary>
    [Fact]
    public void AllMembersMissingTheValue_IsClean()
        => Assert.Empty(Check(Profile(), Record("a", null), Record("b", null)));

    [Fact]
    public void OneValueAndSeveralBlanks_IsClean()
        => Assert.Empty(Check(Profile(), Record("a", "AB111111"), Record("b", null), Record("c", null)));

    [Fact]
    public void AProfileWithNoExclusiveField_IsAlwaysClean()
    {
        var profile = DefaultMatchingProfileProvider.CreatePersonProfile();
        Assert.Empty(Check(profile, Record("a", "AB111111"), Record("b", "ZZ999999")));
    }

    // ── the violation ───────────────────────────────────────────────────────────

    [Fact]
    public void TwoPopulatedValues_IsReported()
    {
        var violations = Check(Profile(), Record("a", "AB111111"), Record("b", "ZZ999999"));

        Assert.Equal(["national_id"], violations);
    }

    /// <summary>
    /// The case this check exists for, and the one measured on people-multi-source. Under
    /// a hypothetical email veto, Henry Hill's four records still form one cluster because
    /// crm-060 has a BLANK email, which bridges three records that are pairwise vetoed.
    /// Every adjacent pair here is individually legal — a to b agree, b carries nothing,
    /// b to c agree — yet the grouping holds two values.
    /// </summary>
    [Fact]
    public void AGroupingBridgedByABlank_IsReported()
    {
        var violations = Check(Profile(),
            Record("a", "AB111111"),
            Record("bridge", null),
            Record("c", "ZZ999999"));

        Assert.Equal(["national_id"], violations);
    }

    [Fact]
    public void ThreeDistinctValues_ReportTheFieldOnce()
    {
        var violations = Check(Profile(),
            Record("a", "AB111111"), Record("b", "ZZ999999"), Record("c", "QQ555555"));

        Assert.Equal(["national_id"], violations);
    }

    // ── it agrees with the veto about what "different" means ────────────────────

    /// <summary>
    /// The check must use the field's own evaluator, not string equality, or it would
    /// report groupings the veto deliberately permitted. `exact` compares over the
    /// durable match-key normalization, so punctuation differences are the same value.
    /// </summary>
    [Fact]
    public void ValuesEqualUnderTheEvaluator_AreNotAViolation()
        => Assert.Empty(Check(Profile(), Record("a", "AB-111111"), Record("b", "ab111111")));

    /// <summary>
    /// Two spellings of one day are one value under `date`, exactly as the veto treats
    /// them. Were this string equality, every grouping whose members wrote the date
    /// differently would be reported.
    /// </summary>
    [Fact]
    public void DateEvaluator_TreatsTwoSpellingsOfOneDayAsOneValue()
        => Assert.Empty(Check(Profile("date"), Record("a", "1990-01-02"), Record("b", "1990/01/02")));

    [Fact]
    public void DateEvaluator_StillReportsGenuinelyDifferentDays()
        => Assert.Equal(["national_id"], Check(Profile("date"), Record("a", "1990-01-02"), Record("b", "1985-06-15")));

    /// <summary>
    /// F55. A declared filler is absent, not a value, and must not count as a second one.
    /// </summary>
    [Fact]
    public void ADeclaredNullEquivalent_IsAbsentNotAValue()
    {
        var profile = Profile(nullEquivalents: ["UNKNOWN"]);
        Assert.Empty(Check(profile, Record("a", "AB111111"), Record("b", "UNKNOWN")));
    }

    /// <summary>
    /// An unparseable value must not hide a genuine conflict behind it. Comparing every
    /// value against the FIRST one looks safe because equality is transitive — but a null
    /// similarity is "not comparable", not "equal", so an unparseable first value would
    /// make every comparison inconclusive and the two real dates behind it would never be
    /// compared with each other. Found by inspection after the first implementation
    /// passed all its other tests.
    /// </summary>
    [Fact]
    public void AnUnparseableValue_DoesNotHideAConflictBehindIt()
    {
        var violations = Check(Profile("date"),
            Record("a", "not-a-date"),
            Record("b", "1990-01-02"),
            Record("c", "1985-06-15"));

        Assert.Equal(["national_id"], violations);
    }

    /// <summary>The counterpart: an unparseable value alone is not itself a conflict.</summary>
    [Fact]
    public void AnUnparseableValueAlongsideAgreeingOnes_IsClean()
        => Assert.Empty(Check(Profile("date"),
            Record("a", "not-a-date"),
            Record("b", "1990-01-02"),
            Record("c", "1990/01/02")));

    // ── several exclusive fields ────────────────────────────────────────────────

    [Fact]
    public void OnlyTheViolatingFieldIsNamed()
    {
        var profile = Profile() with
        {
            Fields =
            [
                new ProfileField { Name = "passport",    SemanticType = SemanticFieldType.SourceIdentifier, Roles = FieldRole.Matchable | FieldRole.Exclusive, SimilarityEvaluator = "exact" },
                new ProfileField { Name = "national_id", SemanticType = SemanticFieldType.SourceIdentifier, Roles = FieldRole.Matchable | FieldRole.Exclusive, SimilarityEvaluator = "exact" }
            ]
        };

        var a = Record("a", null) with { Fields = new Dictionary<string, string> { ["passport"] = "P1", ["national_id"] = "N1" } };
        var b = Record("b", null) with { Fields = new Dictionary<string, string> { ["passport"] = "P1", ["national_id"] = "N2" } };

        Assert.Equal(["national_id"], ClusterExclusivityCheck.Violations([a, b], profile, Evaluators));
    }
}
