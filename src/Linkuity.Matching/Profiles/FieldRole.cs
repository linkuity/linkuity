namespace Linkuity.Matching.Profiles;

/// <summary>
/// Metadata-driven roles a field plays in matching. Composable via [Flags].
/// <see cref="Identifier"/> marks a strong identifier: an exact match on it is
/// decisive MDM evidence (the identifier-weighted scorer floors such a pair to
/// the auto band), and it produces an exact blocking key. An identifier field is
/// normally also <see cref="Matchable"/> (so a similarity signal is produced) and
/// <see cref="Blocking"/> (so candidates sharing it are retrieved).
/// </summary>
[Flags]
public enum FieldRole
{
    None = 0,
    Searchable = 1,
    Matchable = 2,
    Blocking = 4,
    Identifier = 8,

    /// <summary>
    /// F56. "Two different real entities never share this value" — a national ID, a
    /// company registration number, a GTIN. The converse is what this role buys: two
    /// records carrying DIFFERENT values here are different entities, and no
    /// accumulation of similarity elsewhere may overturn it.
    ///
    /// A separate axis from <see cref="Identifier"/>, not a stronger form of it.
    /// Identifier answers "does agreement settle it?"; Exclusive answers "does
    /// disagreement settle it?" All four combinations are real, and naming them is
    /// what makes the distinction usable: a national ID is both; an email address is
    /// only the first (two people rarely share one, but one person holds several); a
    /// date of birth is only the second (millions share a birthday, but a person has
    /// exactly one); a street address is neither.
    ///
    /// Measured on samples/people-multi-source: declaring email Exclusive vetoes 27 of
    /// its 33 accepted pairs and splits it from 10 golden records into 22, every split
    /// wrong. Declaring date_of_birth Exclusive changes that sample not at all.
    ///
    /// The cost, stated rather than left to be discovered: a typo in an exclusive
    /// field causes a permanent false SEPARATION. That is the safe direction of error
    /// under F8's asymmetry — an unmerged duplicate is an inconvenience, a wrong merge
    /// corrupts — but it is a real cost, which is why this is opt-in per field and why
    /// the loader refuses to pair it with a text-similarity evaluator.
    /// </summary>
    Exclusive = 16
}
