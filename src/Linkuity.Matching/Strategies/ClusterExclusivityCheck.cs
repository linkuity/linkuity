using Linkuity.Core.Models;
using Linkuity.Matching.Profiles;

namespace Linkuity.Matching.Strategies;

/// <summary>
/// F56, the grouping-level half. Asserts the invariant the pair veto cannot guarantee on
/// its own: for each exclusive field, the populated values among a grouping's members
/// must be a single value.
///
/// Why this is needed at all. A veto stops a pair, and groupings form by transitive
/// closure, so the two have to be reconciled rather than assumed compatible. Where the
/// exclusive field is populated on both records of every accepted pair, the pair veto is
/// sufficient by itself — every surviving edge joins records holding equal values,
/// equality is transitive, and no connected component can span two values. That is an
/// exact property, not an estimate.
///
/// It weakens in exactly one place. A record MISSING the value carries no constraint, so
/// it can bridge two records that contradict: A joins C, C joins B, C has no value, and A
/// and B share a grouping although the engine vetoed that pair directly. The hole is
/// co-extensive with missingness in that field and nowhere else — not a leak of unknown
/// size.
///
/// It REPORTS; it does not dissolve. Dissolving automatically would need a rule for which
/// edge to drop, and any such rule is both a choice nobody can justify and a threat to
/// F6's order-independence guarantee. It would also break legitimate chains, for the same
/// reason F57 routes rather than rejects. Until F25 exists there is nobody to route to,
/// so the outcome is a record rather than an action.
///
/// The check introduces no number and observes clustering rather than constraining it,
/// which is why it costs order-independence nothing.
/// </summary>
public static class ClusterExclusivityCheck
{
    /// <summary>
    /// The exclusive fields on which this grouping holds more than one populated value.
    /// Empty when the grouping is consistent, which includes the cases where nobody
    /// populated the field and where only one member did.
    ///
    /// Comparison goes through the field's OWN evaluator rather than string equality, so
    /// this agrees with the pair veto by construction about what "a different value"
    /// means. Without that, `exact` treating "AB-111111" and "ab111111" as one value — or
    /// `date` treating two spellings of one day as one — would produce violation reports
    /// for groupings the veto deliberately permitted.
    ///
    /// Absence is decided by <see cref="ProfileField.IsAbsent"/>, the single predicate the
    /// rest of the engine uses, so a blank or a declared filler is not a second value here
    /// either.
    /// </summary>
    public static IReadOnlyList<string> Violations(
        IReadOnlyList<EntityRecord> members,
        MatchingProfile profile,
        IReadOnlyDictionary<string, ISimilarityEvaluator> evaluators)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(evaluators);

        if (members.Count < 2)
            return [];

        List<string>? violations = null;

        foreach (var field in profile.Fields)
        {
            if (!field.Roles.HasFlag(FieldRole.Exclusive))
                continue;

            var populated = new List<string>();
            foreach (var member in members)
            {
                if (member.Fields.TryGetValue(field.Name, out var value) && !field.IsAbsent(value))
                    populated.Add(value!);
            }

            if (populated.Count < 2)
                continue;

            var evaluator = evaluators[field.SimilarityEvaluator ?? "exact"];

            // Every pair, not every value against the first.
            //
            // Comparing against a single representative looks sufficient — equality is
            // transitive, and the loader restricts exclusive fields to evaluators where the
            // top score means equal. It is not, because a null similarity is "not
            // comparable", not "equal". An unparseable representative makes every
            // comparison inconclusive, and two genuinely different values behind it are
            // never compared with each other. Measured: a grouping of [not-a-date,
            // 1990-01-02, 1985-06-15] reported clean.
            //
            // Quadratic in the number of POPULATED values within one grouping, which is
            // bounded by cluster size and small in practice. Correctness is worth more than
            // the saving here.
            var conflicted = false;
            for (var i = 0; i < populated.Count && !conflicted; i++)
            {
                for (var j = i + 1; j < populated.Count; j++)
                {
                    // Null means the evaluator declined to judge — two unparseable dates,
                    // say. That is not a conflict, and it matches the NotComparable outcome
                    // the pair veto also ignores.
                    var similarity = evaluator.Evaluate(populated[i], populated[j], field);
                    if (similarity is null || similarity.Value >= 1.0)
                        continue;

                    conflicted = true;
                    break;
                }
            }

            if (conflicted)
                (violations ??= []).Add(field.Name);
        }

        return violations ?? (IReadOnlyList<string>)[];
    }
}
