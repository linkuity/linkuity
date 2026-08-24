using Linkuity.Core.Models;
using Linkuity.Matching.Profiles;
using Linkuity.Matching.Strategies;

namespace Linkuity.Matching.Tests;

/// <summary>
/// F56. A field declared <see cref="FieldRole.Exclusive"/> means "two different real
/// entities never share this value", so the converse holds: two records carrying
/// DIFFERENT values in it are different entities, and no similarity elsewhere may
/// overturn that.
///
/// This is the detection half. It answers one question — does this pair contradict? —
/// and is deliberately a pure function over the signals, so the engine and both audit
/// services share one definition rather than three that drift.
///
/// The predicate is: outcome Compared, and value strictly below 1.0.
///
/// "Compared" carries the whole of the F11/F55 blank-and-filler handling. The
/// similarity strategy already routes a blank, a missing value, or a declared
/// NullEquivalents sentinel to MissingOneSide/MissingBoth, and an evaluator that
/// declines to judge to NotComparable. Reading only Compared inherits that rather than
/// reimplementing it, which is why a blank can never be read as disagreement.
///
/// 1.0 is not a tuned number. It is the top of the [0,1] similarity range, and the
/// loader restricts exclusive fields to evaluators whose top score means EQUAL rather
/// than merely similar. Nobody sets it and no measurement moves it.
/// </summary>
public class ContradictionCheckTests
{
    private static ProfileField Field(string name, FieldRole roles, string evaluator = "exact") => new()
    {
        Name = name,
        SemanticType = SemanticFieldType.SourceIdentifier,
        Roles = roles,
        SimilarityEvaluator = evaluator
    };

    private static MatchingProfile Profile(params ProfileField[] fields) =>
        DefaultMatchingProfileProvider.CreatePersonProfile() with { Fields = fields };

    private const FieldRole Exclusive = FieldRole.Matchable | FieldRole.Exclusive;

    // ── it fires ────────────────────────────────────────────────────────────────

    [Fact]
    public void DifferentValuesOnAnExclusiveField_Contradict()
    {
        var profile = Profile(Field("national_id", Exclusive));
        var signals = new[] { new SimilaritySignal("national_id", 0.0) };

        Assert.Equal("national_id", ContradictionCheck.FirstContradiction(signals, profile));
    }

    /// <summary>
    /// The `date` evaluator decays rather than dropping to zero: two birthdays a day
    /// apart score about 0.997. The predicate is "below 1.0", not "equals 0", or every
    /// near-miss date would slip through.
    /// </summary>
    [Fact]
    public void NearlyEqualButNotEqual_StillContradicts()
    {
        var profile = Profile(Field("date_of_birth", Exclusive, "date"));
        var signals = new[] { new SimilaritySignal("date_of_birth", 0.99726) };

        Assert.Equal("date_of_birth", ContradictionCheck.FirstContradiction(signals, profile));
    }

    [Fact]
    public void ContradictionOnTheSecondExclusiveField_IsStillFound()
    {
        var profile = Profile(
            Field("passport", Exclusive),
            Field("national_id", Exclusive));
        var signals = new[]
        {
            new SimilaritySignal("passport", 1.0),
            new SimilaritySignal("national_id", 0.0)
        };

        Assert.Equal("national_id", ContradictionCheck.FirstContradiction(signals, profile));
    }

    // ── it does not fire ────────────────────────────────────────────────────────

    [Fact]
    public void EqualValues_DoNotContradict()
    {
        var profile = Profile(Field("national_id", Exclusive));
        var signals = new[] { new SimilaritySignal("national_id", 1.0) };

        Assert.Null(ContradictionCheck.FirstContradiction(signals, profile));
    }

    /// <summary>
    /// F11/F55. A blank, a missing value or a declared filler is not disagreement, and
    /// must never be treated as one. These three outcomes are the only way the engine
    /// says "there was nothing to compare", so acting on Compared alone is what makes
    /// that guarantee hold without restating it.
    /// </summary>
    [Theory]
    [InlineData(ComparisonOutcome.MissingOneSide)]
    [InlineData(ComparisonOutcome.MissingBoth)]
    [InlineData(ComparisonOutcome.NotComparable)]
    public void AbsenceIsNotDisagreement(ComparisonOutcome outcome)
    {
        var profile = Profile(Field("national_id", Exclusive));
        var signals = new[] { new SimilaritySignal("national_id", 0.0, outcome) };

        Assert.Null(ContradictionCheck.FirstContradiction(signals, profile));
    }

    /// <summary>
    /// Exclusivity is opt-in per field. A field the customer has not armed disagrees
    /// all the time and must go on merely diluting the score, as it does today.
    /// </summary>
    [Fact]
    public void ANonExclusiveFieldAtZero_DoesNotContradict()
    {
        var profile = Profile(Field("address_line", FieldRole.Matchable));
        var signals = new[] { new SimilaritySignal("address_line", 0.0) };

        Assert.Null(ContradictionCheck.FirstContradiction(signals, profile));
    }

    /// <summary>
    /// Identifier and Exclusive are independent axes. Email is the measured case:
    /// declaring it exclusive on people-multi-source vetoes 27 of 33 accepted pairs and
    /// splits 10 golden records into 22, every split wrong, because one person holds
    /// several addresses. Agreement is strong evidence; disagreement is evidence of
    /// nothing.
    /// </summary>
    [Fact]
    public void IdentifierWithoutExclusive_DoesNotContradict()
    {
        var profile = Profile(Field("email", FieldRole.Matchable | FieldRole.Identifier));
        var signals = new[] { new SimilaritySignal("email", 0.0) };

        Assert.Null(ContradictionCheck.FirstContradiction(signals, profile));
    }

    [Fact]
    public void NoSignalForTheExclusiveField_DoesNotContradict()
    {
        var profile = Profile(Field("national_id", Exclusive));
        var signals = new[] { new SimilaritySignal("first_name", 0.0) };

        Assert.Null(ContradictionCheck.FirstContradiction(signals, profile));
    }

    [Fact]
    public void NoExclusiveFieldsAtAll_IsAlwaysNull()
    {
        var profile = DefaultMatchingProfileProvider.CreatePersonProfile();
        var signals = profile.Fields.Select(f => new SimilaritySignal(f.Name, 0.0)).ToArray();

        Assert.Null(ContradictionCheck.FirstContradiction(signals, profile));
    }

    [Fact]
    public void EmptySignals_IsNull()
        => Assert.Null(ContradictionCheck.FirstContradiction([], Profile(Field("national_id", Exclusive))));

    /// <summary>
    /// Signal names are matched the way the rest of the engine matches field names:
    /// case-insensitively. A profile declaring `National_ID` and a signal named
    /// `national_id` are the same field, and silently failing to connect them would
    /// disarm the veto without saying so.
    /// </summary>
    [Fact]
    public void FieldNameMatchingIsCaseInsensitive()
    {
        var profile = Profile(Field("National_ID", Exclusive));
        var signals = new[] { new SimilaritySignal("national_id", 0.0) };

        Assert.Equal("National_ID", ContradictionCheck.FirstContradiction(signals, profile));
    }
}
