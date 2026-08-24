using Linkuity.Matching.Profiles;

namespace Linkuity.Matching.Strategies;

/// <summary>
/// F56. Decides whether a pair of records CONTRADICTS — that is, whether they disagree
/// on a field the customer declared <see cref="FieldRole.Exclusive"/>, meaning they are
/// different entities however much else matches.
///
/// A pure function over the signals, deliberately. There are four scoring strategies
/// and <c>EvidenceScoringStrategy</c> is live work, so a rule implemented inside one
/// scorer would be absent from the other three and lost when a scorer is replaced. A
/// contradiction is a property of what the customer declared, not of any scoring
/// algorithm, so it belongs above all of them — and being a function rather than a
/// method means the engine and both audit services share one definition instead of
/// three that drift.
///
/// It deliberately does NOT introduce a <c>Contradicted</c> comparison outcome.
/// <c>IdentifierAwareWeightedScoringStrategy</c> and <c>WeightedScoringStrategy</c>
/// both filter signals to <see cref="ComparisonOutcome.Compared"/> before scoring, so a
/// relabelled signal would be dropped, its weight would leave the weighted mean's
/// denominator, and the pair would score HIGHER than it does today. Leaving the enum
/// alone means that if this veto is ever bypassed, the pair scores exactly as it scores
/// now — no better, no worse. That is the fail-safe direction.
/// </summary>
public static class ContradictionCheck
{
    /// <summary>
    /// The name of the first exclusive field this pair contradicts on, or null when it
    /// contradicts on none.
    ///
    /// Returns the field NAME rather than a bool so an explanation can say which
    /// declaration refused the pair. It returns the name only, never the two values:
    /// score breakdowns carry similarities rather than raw field values today, and a
    /// veto is not the place to start emitting customer data into logs and reports.
    ///
    /// The predicate is: outcome <see cref="ComparisonOutcome.Compared"/>, and value
    /// strictly below 1.0.
    ///
    /// Reading only <c>Compared</c> is what makes F11 and F55 hold here without being
    /// restated. The similarity strategy already routes a blank, a missing value, or a
    /// declared <c>NullEquivalents</c> sentinel to MissingOneSide/MissingBoth, and an
    /// evaluator that declines to judge to NotComparable. A blank is therefore never
    /// disagreement, by construction rather than by a rule that could be forgotten.
    ///
    /// 1.0 is not a tuned number and no epsilon is needed. It is the top of the [0,1]
    /// similarity range, and the profile loader restricts an exclusive field to
    /// evaluators whose top score means EQUAL rather than merely similar. All three
    /// return the literal 1.0 on equality before any arithmetic runs: exact compares
    /// normalized tokens ordinally, date returns 1.0 when the day difference is zero
    /// and only then decays, numeric returns 1.0 when the parsed values are equal.
    /// Below 1.0 therefore means "not the same value", exactly.
    /// </summary>
    public static string? FirstContradiction(
        IReadOnlyList<SimilaritySignal> signals, MatchingProfile profile)
    {
        ArgumentNullException.ThrowIfNull(signals);
        ArgumentNullException.ThrowIfNull(profile);

        if (signals.Count == 0)
            return null;

        // Built per call rather than cached on the profile: profiles are records that
        // callers derive with `with`, so a cache keyed on identity would go stale on a
        // variant and silently disarm the veto for it.
        var exclusive = profile.Fields
            .Where(f => f.Roles.HasFlag(FieldRole.Exclusive))
            .ToDictionary(f => f.Name, f => f.Name, StringComparer.OrdinalIgnoreCase);

        if (exclusive.Count == 0)
            return null;

        foreach (var signal in signals)
        {
            if (signal.Outcome != ComparisonOutcome.Compared)
                continue;
            if (signal.Value >= 1.0)
                continue;
            // The declared name, not the signal's, so an explanation quotes the profile
            // back to the reader in the spelling they wrote it.
            if (exclusive.TryGetValue(signal.Name, out var declaredName))
                return declaredName;
        }

        return null;
    }
}
