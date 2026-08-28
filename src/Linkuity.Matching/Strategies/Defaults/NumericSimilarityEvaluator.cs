using System.Globalization;
using System.Numerics;
using Linkuity.Matching.Profiles;

namespace Linkuity.Matching.Strategies.Defaults;

/// <summary>
/// Numeric similarity. 1.0 when the two values are the same number. With
/// EvaluatorOptions["numeric.tolerance"] (absolute) similarity decays linearly to
/// 0 at the tolerance. Else with EvaluatorOptions["numeric.maxPercentDiff"]
/// (fractional, e.g. "0.1" = 10%) it decays linearly to 0 at that percentage.
/// Else it falls back to 1 - relativeDifference. Returns null when either side is
/// unparseable (non-comparable).
/// <para>
/// <b>Equality is decided exactly, not by the parsed doubles.</b> A double carries about
/// fifteen significant digits, so <c>900000000000000001</c> and <c>900000000000000002</c>
/// parse to the same value and used to compare equal. That is F62's cardinal failure —
/// normalization must never silently discard what distinguishes two values — and under F56
/// it disarmed the veto on precisely the long registration numbers the veto exists for,
/// `numeric` being one of only three comparisons the loader permits on an exclusive field.
/// requirements.md calls it a defect to fix rather than a property to document.
/// </para>
/// <para>
/// What deliberately did NOT change: choosing this evaluator is the customer's way of saying
/// the field is a number, so <c>007</c> and <c>7</c> are the same value and leading zeros
/// carry no meaning. F62 says so explicitly. That is why equality is decided on parsed
/// numeric values rather than on the written strings — comparing text would fix the precision
/// defect by breaking something the customer asked for.
/// </para>
/// <para>
/// Residual: a pair that neither <see cref="BigInteger"/> nor <see cref="decimal"/> accepts —
/// exponent forms beyond decimal's range, or a currency-symbol form — still falls back to
/// double equality, and inherits its precision there. Those are not identifier shapes, and
/// the fallback is no worse than the behaviour this replaced.
/// </para>
/// </summary>
public sealed class NumericSimilarityEvaluator : ISimilarityEvaluator
{
    /// <summary>Integers of any length, including leading zeros and a leading sign.</summary>
    private const NumberStyles IntegerStyles = NumberStyles.Integer | NumberStyles.AllowThousands;

    /// <summary>Anything with a fractional part or an exponent, within decimal's range.</summary>
    private const NumberStyles DecimalStyles = NumberStyles.Float | NumberStyles.AllowThousands;

    public string Name => "numeric";

    public double? Evaluate(string left, string right, ProfileField field)
    {
        if (!TryParse(left, out var a) || !TryParse(right, out var b))
            return null;

        if (AreSameNumber(left, right, a, b))
            return 1.0;

        var tolerance = ReadOption(field, "numeric.tolerance");
        if (tolerance is > 0)
        {
            var diff = Math.Abs(a - b);
            return diff >= tolerance.Value ? 0.0 : BelowOne(1.0 - diff / tolerance.Value);
        }

        var scale = Math.Max(Math.Abs(a), Math.Abs(b));
        if (scale == 0)
            // Both sides round to zero as doubles yet are not the same number — a denormal
            // against a literal zero, say. They are as close as two unequal values get, which
            // is what BelowOne means; returning 1.0 here would reopen the hole this closes.
            return BelowOne(1.0);

        var percentDiff = Math.Abs(a - b) / scale;

        var maxPercentDiff = ReadOption(field, "numeric.maxPercentDiff");
        if (maxPercentDiff is > 0)
            return percentDiff >= maxPercentDiff.Value ? 0.0 : BelowOne(1.0 - percentDiff / maxPercentDiff.Value);

        return BelowOne(Math.Max(0.0, 1.0 - percentDiff));
    }

    /// <summary>
    /// Whether the two written values denote the same number, decided without going through a
    /// double where that is possible.
    /// <para>
    /// <see cref="BigInteger"/> first, because it is unbounded: two thirty-digit registration
    /// numbers differing in their last digit compare unequal, which no fixed-width type can
    /// manage. Then <see cref="decimal"/>, which is exact to 28-29 significant digits and
    /// compares by value rather than by scale, so <c>1.50</c> and <c>1.5</c> agree while
    /// <c>1.50</c> and <c>1.51</c> do not. Both normalize leading zeros and a leading sign as a
    /// side effect of parsing, which is the behaviour the customer asked for by declaring the
    /// field numeric.
    /// </para>
    /// </summary>
    private static bool AreSameNumber(string left, string right, double a, double b)
    {
        if (BigInteger.TryParse(left, IntegerStyles, CultureInfo.InvariantCulture, out var leftInteger)
            && BigInteger.TryParse(right, IntegerStyles, CultureInfo.InvariantCulture, out var rightInteger))
            return leftInteger == rightInteger;

        if (decimal.TryParse(left, DecimalStyles, CultureInfo.InvariantCulture, out var leftDecimal)
            && decimal.TryParse(right, DecimalStyles, CultureInfo.InvariantCulture, out var rightDecimal))
            return leftDecimal == rightDecimal;

        return a == b;
    }

    /// <summary>
    /// Caps a similarity strictly below 1.0, for a pair already established as different numbers.
    /// <para>
    /// Necessary because the decay arithmetic runs on doubles, and it re-introduces at the
    /// arithmetic exactly what <see cref="AreSameNumber"/> removes at the parse: the relative
    /// difference between two eighteen-digit identifiers is about 1e-18, and <c>1.0 - 1e-18</c>
    /// rounds to precisely 1.0. Without this cap the fix would be defeated one line later.
    /// </para>
    /// <para>
    /// <see cref="Math.BitDecrement"/> is the largest double below 1.0, so this is a
    /// representation boundary rather than a tuned epsilon — nobody sets it and no measurement
    /// moves it. That matters because callers read 1.0 as "the same value": F56's veto fires on
    /// strictly-below-1.0 and nothing else, so an unequal pair must never produce 1.0. Any
    /// genuine decay result is far below the cap and passes through untouched.
    /// </para>
    /// </summary>
    private static double BelowOne(double similarity) => Math.Min(similarity, Math.BitDecrement(1.0));

    /// <summary>
    /// Parses a comparable number. <c>double.TryParse</c> accepts the literals "NaN",
    /// "Infinity" and "-Infinity", which are not values this evaluator can compare: NaN loses
    /// every comparison including equality, so it propagated through the arithmetic and returned
    /// NaN as a similarity. That NaN then failed every threshold test and put the pair silently
    /// in no-match — a wrong answer indistinguishable from a legitimate one.
    ///
    /// Rejecting them here yields null, which the evaluator already documents as
    /// "non-comparable" and which callers already handle.
    /// </summary>
    private static bool TryParse(string value, out double parsed)
        => double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out parsed)
           && !double.IsNaN(parsed)
           && !double.IsInfinity(parsed);

    private static double? ReadOption(ProfileField field, string key)
        => field.EvaluatorOptions is not null
           && field.EvaluatorOptions.TryGetValue(key, out var raw)
           && double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}
