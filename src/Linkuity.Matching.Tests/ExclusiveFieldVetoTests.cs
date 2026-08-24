using Linkuity.Core.Models;
using Linkuity.Matching.Profiles;
using Linkuity.Matching.Strategies;

namespace Linkuity.Matching.Tests;

/// <summary>
/// F56 enforcement, end to end through the engine. The detection function is tested in
/// <see cref="ContradictionCheckTests"/>; this asserts that a contradicted pair never
/// becomes a candidate, whatever the score would otherwise have been.
///
/// The case that matters is a pair the engine would MERGE without the veto. A test that
/// only proves a low-scoring pair stays unmerged proves nothing — the score already did
/// that. Each test here therefore asserts both halves: merged without the role, refused
/// with it, on the same records.
/// </summary>
public class ExclusiveFieldVetoTests
{
    private static IMatchingEngine Engine() => new MatchingEngine(MatchingDefaults.CreateRegistry());

    /// <summary>
    /// Two records that agree on everything the profile scores except one field. With
    /// national_id merely Matchable they merge; with it Exclusive they must not.
    /// </summary>
    private static MatchingProfile Profile(bool exclusive)
    {
        var idRoles = FieldRole.Matchable | (exclusive ? FieldRole.Exclusive : FieldRole.None);
        return new MatchingProfile
        {
            ContentType = "person",
            Fields =
            [
                new ProfileField { Name = "first_name", SemanticType = SemanticFieldType.FirstName, Roles = FieldRole.Matchable | FieldRole.Blocking, SimilarityEvaluator = "exact", Weight = 1.0 },
                // Identifier on purpose: it makes the 0.98 identifier floor fire, so the
                // baseline pair genuinely AUTO-merges rather than landing in review. A veto
                // that only suppresses a review-band pair would prove very little -- the
                // shipped samples merge almost entirely via this floor.
                new ProfileField { Name = "last_name",  SemanticType = SemanticFieldType.LastName,  Roles = FieldRole.Matchable | FieldRole.Blocking | FieldRole.Identifier, SimilarityEvaluator = "exact", Weight = 3.0 },
                new ProfileField { Name = "national_id", SemanticType = SemanticFieldType.SourceIdentifier, Roles = idRoles, SimilarityEvaluator = "exact", Weight = 1.0 }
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
    }

    private static EntityRecord Record(string id, string first, string last, string? nationalId)
    {
        var fields = new Dictionary<string, string>
        {
            ["first_name"] = first,
            ["last_name"] = last
        };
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

    // ── the veto changes the outcome ────────────────────────────────────────────

    [Fact]
    public void WithoutTheRole_TheyAutoMerge()
    {
        var incoming = Record("a", "Jane", "Smith", "AB111111");
        var corpus = new[] { Record("b", "Jane", "Smith", "ZZ999999") };

        var result = Engine().Resolve(incoming, corpus, Profile(exclusive: false));

        Assert.Equal(MatchDecision.AutoMatch, result.Decision);
        Assert.Single(result.Candidates);
    }

    /// <summary>The requirement itself: no accumulation of similarity may overturn it.</summary>
    [Fact]
    public void WithTheRole_TheContradictedPairIsRefused()
    {
        var incoming = Record("a", "Jane", "Smith", "AB111111");
        var corpus = new[] { Record("b", "Jane", "Smith", "ZZ999999") };

        var result = Engine().Resolve(incoming, corpus, Profile(exclusive: true));

        Assert.Empty(result.Candidates);
        Assert.NotEqual(MatchDecision.AutoMatch, result.Decision);
    }

    [Fact]
    public void AgreeingOnTheExclusiveField_StillMerges()
    {
        var incoming = Record("a", "Jane", "Smith", "AB111111");
        var corpus = new[] { Record("b", "Jane", "Smith", "AB111111") };

        var result = Engine().Resolve(incoming, corpus, Profile(exclusive: true));

        Assert.Equal(MatchDecision.AutoMatch, result.Decision);
        Assert.Single(result.Candidates);
    }

    // ── F11/F55: absence is not disagreement ────────────────────────────────────

    /// <summary>
    /// A blank must never be read as disagreement. This is also the record shape that
    /// creates F56's transitive hole — a value-less record can bridge two that
    /// contradict — which is why Stage 2 adds a post-cluster invariant check. Here it
    /// must simply not veto.
    /// </summary>
    [Fact]
    public void AMissingExclusiveValue_DoesNotVeto()
    {
        var incoming = Record("a", "Jane", "Smith", null);
        var corpus = new[] { Record("b", "Jane", "Smith", "ZZ999999") };

        var result = Engine().Resolve(incoming, corpus, Profile(exclusive: true));

        Assert.Equal(MatchDecision.AutoMatch, result.Decision);
    }

    [Fact]
    public void BothMissingTheExclusiveValue_DoesNotVeto()
    {
        var incoming = Record("a", "Jane", "Smith", null);
        var corpus = new[] { Record("b", "Jane", "Smith", null) };

        var result = Engine().Resolve(incoming, corpus, Profile(exclusive: true));

        Assert.Equal(MatchDecision.AutoMatch, result.Decision);
    }

    // ── the veto beats the identifier floor ─────────────────────────────────────

    /// <summary>
    /// Names what the two tests above jointly prove. The identifier floor forces a pair
    /// to 0.98 on an exact identifier match, and that is how almost every merge in the
    /// shipped samples is carried — 31 of people-multi-source's 33 accepted pairs score
    /// exactly 0.98. The veto must outrank it: agreeing on an identifier cannot rescue a
    /// pair that contradicts on an exclusive field. Were the veto applied after scoring
    /// rather than before a candidate is accepted, the floor would win.
    /// </summary>
    [Fact]
    public void TheVetoBeatsTheIdentifierFloor()
    {
        var incoming = Record("a", "Jane", "Smith", "AB111111");
        var corpus = new[] { Record("b", "Jane", "Smith", "ZZ999999") };

        var floored = Engine().Resolve(incoming, corpus, Profile(exclusive: false));
        Assert.Equal(MatchDecision.AutoMatch, floored.Decision);
        Assert.Equal(0.98, floored.FinalScore, 3);   // the floor, not the weighted mean

        var vetoed = Engine().Resolve(incoming, corpus, Profile(exclusive: true));
        Assert.Empty(vetoed.Candidates);
    }

    // ── nothing changes for profiles that do not opt in ─────────────────────────

    [Fact]
    public void AProfileWithNoExclusiveField_IsUnaffected()
    {
        var profile = DefaultMatchingProfileProvider.CreatePersonProfile();
        var incoming = Record("a", "Jane", "Smith", "AB111111");
        var corpus = new[] { Record("b", "Jane", "Smith", "ZZ999999") };

        var result = Engine().Resolve(incoming, corpus, profile);

        Assert.NotEmpty(result.Candidates);
    }
}
