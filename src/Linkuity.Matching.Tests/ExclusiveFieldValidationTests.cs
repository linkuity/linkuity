using Linkuity.Matching.Profiles;
using Linkuity.Matching.Profiles.Configuration;

namespace Linkuity.Matching.Tests;

/// <summary>
/// F56 load-time validation. The veto is the most destructive act in this design — it
/// refuses a merge outright and cannot be outvoted — so a profile that declares it in a
/// way that cannot work is refused when it loads, not warned about at match time.
///
/// Load-time rather than a test, for the reason the existing evidence rules give: a
/// test only protects the profiles we ship.
/// </summary>
public class ExclusiveFieldValidationTests
{
    private static string Json(
        string fieldLine,
        string similarity = "field-weighted",
        string scoring = "identifier-weighted",
        string extra = "") => $$"""
    {
      "contentType": "person",
      "fields": [
        { "name": "source",     "semanticType": "SourceIdentifier", "roles": [] },
        { "name": "last_name",  "semanticType": "LastName",  "roles": ["Searchable","Matchable"], "similarityEvaluator": "fuzzy", "weight": 2.0 },
        {{fieldLine}}
      ],
      {{extra}}
      "normalizationStrategy": "identity",
      "blockingStrategies": ["exact-value"],
      "candidateRetrievalStrategy": "linear",
      "similarityStrategy": "{{similarity}}",
      "scoringStrategy": "{{scoring}}",
      "decisionStrategy": "threshold",
      "clusteringStrategy": "union-find",
      "autoMatchThreshold": 0.90,
      "reviewThreshold": 0.75
    }
    """;

    private static MatchingProfileConfigException Rejects(string json)
        => Assert.Throws<MatchingProfileConfigException>(
            () => new MatchingProfileConfigLoader().LoadFromJson(json, MatchingDefaults.CreateRegistry()));

    // ── accepted ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("exact")]
    [InlineData("date")]
    [InlineData("numeric")]
    public void EqualityEvaluatorsAreAccepted(string evaluator)
    {
        var json = Json($$"""{ "name": "national_id", "semanticType": "SourceIdentifier", "roles": ["Matchable","Exclusive"], "similarityEvaluator": "{{evaluator}}" }""");
        var profile = new MatchingProfileConfigLoader().LoadFromJson(json, MatchingDefaults.CreateRegistry());

        var field = profile.Fields.Single(f => f.Name == "national_id");
        Assert.True(field.Roles.HasFlag(FieldRole.Exclusive));
    }

    /// <summary>
    /// An omitted evaluator defaults to "exact" in WeightedFieldSimilarityStrategy,
    /// which is permitted. Rejecting a null here would refuse a valid profile.
    /// </summary>
    [Fact]
    public void OmittedEvaluatorIsAccepted_BecauseItDefaultsToExact()
    {
        var json = Json("""{ "name": "national_id", "semanticType": "SourceIdentifier", "roles": ["Matchable","Exclusive"] }""");
        var profile = new MatchingProfileConfigLoader().LoadFromJson(json, MatchingDefaults.CreateRegistry());

        Assert.True(profile.Fields.Single(f => f.Name == "national_id").Roles.HasFlag(FieldRole.Exclusive));
    }

    [Fact]
    public void ExclusiveComposesWithIdentifier()
    {
        var json = Json("""{ "name": "gtin", "semanticType": "Gtin", "roles": ["Matchable","Blocking","Identifier","Exclusive"], "similarityEvaluator": "exact" }""");
        var profile = new MatchingProfileConfigLoader().LoadFromJson(json, MatchingDefaults.CreateRegistry());

        var field = profile.Fields.Single(f => f.Name == "gtin");
        Assert.True(field.Roles.HasFlag(FieldRole.Identifier));
        Assert.True(field.Roles.HasFlag(FieldRole.Exclusive));
    }

    // ── rule 1: must be Matchable ───────────────────────────────────────────────

    /// <summary>
    /// An exclusive field that produces no similarity signal can never veto anything.
    /// The profile would be saying something it cannot mean.
    /// </summary>
    [Fact]
    public void ExclusiveWithoutMatchable_IsRejected()
    {
        var ex = Rejects(Json("""{ "name": "national_id", "semanticType": "SourceIdentifier", "roles": ["Exclusive"], "similarityEvaluator": "exact" }"""));

        Assert.Contains("national_id", ex.Message);
        Assert.Contains("Matchable", ex.Message);
    }

    // ── rule 2: equality evaluators only ────────────────────────────────────────

    /// <summary>
    /// The failure runs in BOTH directions, which is why this is a refusal and not a
    /// warning. Measured: fuzzy scores "John Smith" against "Smith John" at 0.99 or
    /// better although the values differ, so a veto built on it stays SILENT on a real
    /// contradiction; it also returns 0.8800 for AB123456 against AB123457, so it
    /// FIRES on a near-miss. Refusing the combination is cheaper than documenting when
    /// it misbehaves.
    /// </summary>
    [Theory]
    [InlineData("fuzzy")]
    [InlineData("jaccard")]
    [InlineData("ngram")]
    [InlineData("canonical-jaccard")]
    public void TextSimilarityEvaluatorsAreRejected(string evaluator)
    {
        var ex = Rejects(Json($$"""{ "name": "national_id", "semanticType": "SourceIdentifier", "roles": ["Matchable","Exclusive"], "similarityEvaluator": "{{evaluator}}" }"""));

        Assert.Contains("national_id", ex.Message);
        Assert.Contains(evaluator, ex.Message);
    }

    // ── rule 3: per-field signals only ──────────────────────────────────────────

    /// <summary>
    /// DefaultSimilarityStrategy emits whole-record aggregates, so it structurally
    /// cannot carry a per-field contradiction. Silently never firing is the worst
    /// outcome available, so the pairing is refused.
    ///
    /// Paired with the "default" SCORER on purpose. The first draft of this test used
    /// identifier-weighted, which the loader already rejects for a different reason —
    /// its Consumes does not match the strategy's Produces — so the assertion passed
    /// without this rule ever running. A default/default profile is otherwise valid,
    /// which makes the Exclusive role the only thing wrong with it.
    /// </summary>
    [Fact]
    public void AggregateSimilarityStrategy_IsRejected()
    {
        var ex = Rejects(Json(
            """{ "name": "national_id", "semanticType": "SourceIdentifier", "roles": ["Matchable","Exclusive"], "similarityEvaluator": "exact" }""",
            similarity: "default",
            scoring: "default"));

        Assert.Contains("national_id", ex.Message);
        Assert.Contains("Aggregate", ex.Message);
    }

    /// <summary>
    /// The counterpart, proving the rule above is the ONLY thing rejecting that
    /// profile: the same default/default pairing without the Exclusive role loads fine.
    /// Without this, the test above could be passing on an unrelated rejection again.
    /// </summary>
    [Fact]
    public void AggregateStrategies_LoadFineWithoutAnExclusiveField()
    {
        var json = Json(
            """{ "name": "national_id", "semanticType": "SourceIdentifier", "roles": ["Matchable"], "similarityEvaluator": "exact" }""",
            similarity: "default",
            scoring: "default");

        var profile = new MatchingProfileConfigLoader().LoadFromJson(json, MatchingDefaults.CreateRegistry());
        Assert.Equal("default", profile.SimilarityStrategy);
    }

    // ── rule 4: not consumed by a comparison ────────────────────────────────────

    /// <summary>
    /// A field named by a ProfileComparison produces no signal of its own — the
    /// comparison emits one signal for the whole group, which is what makes its "one
    /// fact, one contribution" rule true. An exclusive field named by a comparison
    /// would therefore never produce the signal the veto reads, and would silently
    /// never fire.
    /// </summary>
    [Fact]
    public void ExclusiveFieldNamedByAComparison_IsRejected()
    {
        var json = $$"""
        {
          "contentType": "person",
          "fields": [
            { "name": "source",      "semanticType": "SourceIdentifier", "roles": [] },
            { "name": "postal_code", "semanticType": "PostalCode",  "roles": ["Matchable","Exclusive"], "similarityEvaluator": "exact",
              "evidence": { "sameEntityAgreement": 0.9, "chanceAgreement": 0.1, "maxAgreementBits": 0.5 } },
            { "name": "address_line","semanticType": "AddressLine", "roles": ["Matchable"], "similarityEvaluator": "exact",
              "evidence": { "sameEntityAgreement": 0.9, "chanceAgreement": 0.1, "maxAgreementBits": 0.5 } }
          ],
          "comparisons": [
            { "name": "location", "fields": ["postal_code","address_line"],
              "levels": [
                { "name": "exact", "requirements": [ { "field": "postal_code", "minSimilarity": 1.0 } ],
                  "evidence": { "sameEntityRate": 0.9, "chanceRate": 0.1, "maxBits": 0.5 } },
                { "name": "other", "requirements": [],
                  "evidence": { "sameEntityRate": 0.1, "chanceRate": 0.9 } }
              ] }
          ],
          "normalizationStrategy": "identity",
          "blockingStrategies": ["exact-value"],
          "candidateRetrievalStrategy": "linear",
          "similarityStrategy": "field-weighted",
          "scoringStrategy": "evidence",
          "decisionStrategy": "threshold",
          "clusteringStrategy": "union-find",
          "autoMatchThreshold": 0.90,
          "reviewThreshold": 0.75
        }
        """;

        var ex = Rejects(json);

        Assert.Contains("postal_code", ex.Message);
        Assert.Contains("location", ex.Message);
    }

    // ── nothing changes for profiles that do not opt in ─────────────────────────

    [Fact]
    public void BuiltInProfilesStillLoad_AndDeclareNoExclusiveField()
    {
        foreach (var profile in new[]
                 {
                     DefaultMatchingProfileProvider.CreatePersonProfile(),
                     DefaultMatchingProfileProvider.CreateOrganizationProfile()
                 })
        {
            Assert.DoesNotContain(profile.Fields, f => f.Roles.HasFlag(FieldRole.Exclusive));
        }
    }
}
