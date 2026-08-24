using System.Text.Json;
using Linkuity.Core.Models;
using Linkuity.Core.Normalization;
using Linkuity.Matching.Extraction;
using Linkuity.Matching.Strategies;

namespace Linkuity.Matching.Profiles.Configuration;

/// <summary>
/// Loads a <see cref="MatchingProfile"/> from JSON configuration and validates
/// every strategy / evaluator / semantic-type / role name against a live
/// <see cref="IStrategyRegistry"/>. Authoring a new content-type profile is
/// therefore a pure data change: no engine code is touched.
/// </summary>
public sealed class MatchingProfileConfigLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public MatchingProfile LoadFromJson(string json, IStrategyRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(registry);

        MatchingProfileDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<MatchingProfileDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new MatchingProfileConfigException($"Matching profile JSON is not valid: {ex.Message}", ex);
        }

        if (document is null)
            throw new MatchingProfileConfigException("Matching profile JSON deserialized to null.");

        return Build(document, registry, source: "<json>");
    }

    public MatchingProfile LoadFromFile(string path, IStrategyRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(registry);
        if (!File.Exists(path))
            throw new MatchingProfileConfigException($"Matching profile file not found: '{path}'.");

        var json = File.ReadAllText(path);
        var source = Path.GetFileName(path);

        MatchingProfileDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<MatchingProfileDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new MatchingProfileConfigException($"Matching profile '{source}' JSON is not valid: {ex.Message}", ex);
        }

        if (document is null)
            throw new MatchingProfileConfigException($"Matching profile '{source}' JSON deserialized to null.");

        return Build(document, registry, source);
    }

    public IReadOnlyList<MatchingProfile> LoadFromDirectory(string directory, IStrategyRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(registry);
        if (!Directory.Exists(directory))
            throw new MatchingProfileConfigException($"Matching profile directory not found: '{directory}'.");

        return Directory.EnumerateFiles(directory, "*.profile.json")
            .OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal)
            .Select(p => LoadFromFile(p, registry))
            .ToList();
    }

    private static MatchingProfile Build(MatchingProfileDocument document, IStrategyRegistry registry, string source)
    {
        var contentType = Require(document.ContentType, "contentType", source);

        if (document.Fields is null || document.Fields.Count == 0)
            throw new MatchingProfileConfigException($"Matching profile '{source}' must declare at least one field.");

        var fields = document.Fields.Select(f => BuildField(f, registry, source)).ToList();

        var duplicate = fields
            .GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new MatchingProfileConfigException($"Matching profile '{source}' declares field '{duplicate.Key}' more than once.");

        // Derived fields, validated here rather than in BuildField because every rule below is
        // about a field's relationship to ANOTHER field, which BuildField cannot see. A bad
        // reference must fail at load: at match time it would silently produce an empty derived
        // field, which scores as missing rather than as an error.
        foreach (var field in fields)
        {
            if (field.SourceField is null && field.Extractor is null)
                continue;

            if (field.SourceField is null || field.Extractor is null)
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{field.Name}' declares only one of " +
                    "'sourceField' and 'extractor'. A derived field needs both: one says where the " +
                    "value comes from, the other how to read it.");

            if (!ValueExtractors.Default.ContainsKey(field.Extractor))
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{field.Name}' names unknown extractor " +
                    $"'{field.Extractor}'. Registered: {string.Join(", ", ValueExtractors.Default.Keys.OrderBy(k => k, StringComparer.Ordinal))}.");

            var sourceDeclared = fields.FirstOrDefault(
                f => string.Equals(f.Name, field.SourceField, StringComparison.OrdinalIgnoreCase));
            if (sourceDeclared is null)
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{field.Name}' derives from '{field.SourceField}', " +
                    "which the profile does not declare.");

            if (ReferenceEquals(sourceDeclared, field))
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{field.Name}' derives from itself.");

            // One level only. Chained derivation would make the result depend on the order fields
            // are processed, and nothing needs it; the rule is a guard, not a limitation felt.
            if (sourceDeclared.IsDerived)
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{field.Name}' derives from " +
                    $"'{sourceDeclared.Name}', which is itself derived. Derivation is one level deep.");
        }

        var comparisons = BuildComparisons(document, fields, source);

        // Members of one alias group must be priced identically: they are the same fact, so
        // differing parameters mean the score depends on which spelling a source happened to use.
        foreach (var group in fields.Where(f => f.AliasGroup is not null).GroupBy(f => f.AliasGroup!, StringComparer.Ordinal))
        {
            var distinct = group.Select(f => f.Evidence).Distinct().Count();
            if (distinct > 1)
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' alias group '{group.Key}' has fields with different " +
                    $"evidence parameters ({string.Join(", ", group.Select(f => f.Name))}). Members of an " +
                    "alias group are the same fact and must be priced the same.");
        }

        var normalization = Require(document.NormalizationStrategy, "normalizationStrategy", source);
        RequireRegistered(registry.Normalization, normalization, "normalization strategy", source);

        var blocking = RequireList(document.BlockingStrategies, "blockingStrategies", source);
        foreach (var name in blocking)
            RequireRegistered(registry.Blocking, name, "blocking strategy", source);

        var retrieval = Require(document.CandidateRetrievalStrategy, "candidateRetrievalStrategy", source);
        RequireRegistered(registry.CandidateRetrieval, retrieval, "candidate-retrieval strategy", source);

        var similarity = Require(document.SimilarityStrategy, "similarityStrategy", source);
        RequireRegistered(registry.Similarity, similarity, "similarity strategy", source);

        var scoring = Require(document.ScoringStrategy, "scoringStrategy", source);
        RequireRegistered(registry.Scoring, scoring, "scoring strategy", source);

        // Only the evidence scorer knows what a comparison level is. The older scorers resolve a
        // signal by field name, would find none for a comparison, and would silently drop the
        // whole location fact rather than fail — the pair would score as though address had never
        // been considered.
        if (comparisons.Count > 0 && scoring != "evidence")
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' declares comparisons but uses the '{scoring}' scoring " +
                "strategy. Comparison levels carry their own evidence and only the 'evidence' scorer " +
                "reads them; any other scorer would drop the comparison silently.");

        var decision = Require(document.DecisionStrategy, "decisionStrategy", source);
        RequireRegistered(registry.Decision, decision, "decision strategy", source);

        var clustering = Require(document.ClusteringStrategy, "clusteringStrategy", source);
        RequireRegistered(registry.Clustering, clustering, "clustering strategy", source);

        // A similarity strategy that emits whole-record aggregates and a scorer that expects one
        // signal per field will happily run together and produce a number. The scorer finds no
        // field named "shared-blocking-keys", weighs nothing, and returns a score unrelated to
        // the records. Rejecting the pairing here is the only place it can be caught before it
        // reaches a merge decision.
        var produces = registry.Similarity[similarity].Produces;
        var consumes = registry.Scoring[scoring].Consumes;
        if (produces != consumes)
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' pairs similarityStrategy '{similarity}' (emits {produces} signals) " +
                $"with scoringStrategy '{scoring}' (expects {consumes} signals). They cannot be combined: the " +
                "scorer would consume signals it cannot interpret and return a meaningless score.");

        var auto = RequireDouble(document.AutoMatchThreshold, "autoMatchThreshold", source);
        var review = RequireDouble(document.ReviewThreshold, "reviewThreshold", source);

        // Thresholds are validated against the scale the chosen scorer actually produces, not
        // against an assumed [0,1]. MatchThresholds owns those rules, including the requirement
        // that autoMatchThreshold be strictly greater than reviewThreshold.
        var scale = registry.Scoring[scoring].Scale;
        try
        {
            _ = new MatchThresholds(auto, review, scale);
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
        {
            // Name the JSON keys, not MatchThresholds' parameter names: the reader has to edit
            // 'autoMatchThreshold' in a file, and 'autoMatch' does not appear there.
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' has invalid autoMatchThreshold ({auto}) / reviewThreshold ({review}) " +
                $"for scoringStrategy '{scoring}' on the {scale} scale. {ReasonOf(ex)}");
        }

        // F56. A field declared Exclusive vetoes a merge outright and cannot be outvoted, so a
        // profile that declares it in a way that cannot work is refused here rather than warned
        // about at match time. The failure this prevents is a veto that silently never fires —
        // a customer believing their national-ID column protects them when nothing reads it.
        foreach (var exclusiveField in fields.Where(f => f.Roles.HasFlag(FieldRole.Exclusive)))
        {
            // A field that produces no similarity signal can never veto anything.
            if (!exclusiveField.Roles.HasFlag(FieldRole.Matchable))
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{exclusiveField.Name}' is Exclusive but not " +
                    "Matchable. An exclusive field vetoes a merge when the two values differ, which " +
                    "requires a similarity signal, which requires the Matchable role.");

            // Only evaluators whose top score means EQUAL, not merely similar. The failure runs
            // both ways, which is why this is a refusal rather than a warning: fuzzy scores
            // "John Smith" against "Smith John" at 0.99 or better although the values differ, so
            // a veto built on it stays silent on a genuine contradiction; it also returns 0.88
            // for AB123456 against AB123457, so it fires on a near-miss. A null evaluator
            // defaults to "exact" in WeightedFieldSimilarityStrategy, so it must be resolved
            // before checking or a valid profile would be refused.
            var exclusiveEvaluator = exclusiveField.SimilarityEvaluator ?? "exact";
            if (exclusiveEvaluator is not ("exact" or "date" or "numeric"))
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{exclusiveField.Name}' is Exclusive but uses " +
                    $"similarityEvaluator '{exclusiveEvaluator}'. An exclusive field must be compared " +
                    "for equality, not similarity: only 'exact', 'date' and 'numeric' return 1.0 " +
                    "exactly when two values are the same value. A text-similarity evaluator would " +
                    "both miss real contradictions and fire on near-misses.");

            // DefaultSimilarityStrategy emits whole-record aggregates and structurally cannot
            // carry a per-field contradiction, so the veto could never fire.
            var produced = registry.Similarity[similarity].Produces;
            if (produced != SignalShape.PerField)
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{exclusiveField.Name}' is Exclusive but " +
                    $"similarityStrategy '{similarity}' emits {produced} signals. An exclusive field " +
                    "needs a per-field signal to compare against; with aggregate signals the veto " +
                    "could never fire.");

            // A field named by a comparison produces no signal of its own — the comparison emits
            // one for the whole group, which is what makes its "one fact, one contribution" rule
            // true rather than aspirational. The veto resolves signals by field name and would
            // find none.
            var consuming = comparisons.FirstOrDefault(
                c => c.Fields.Any(m => string.Equals(m, exclusiveField.Name, StringComparison.OrdinalIgnoreCase)));
            if (consuming is not null)
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{exclusiveField.Name}' is Exclusive but is " +
                    $"named by comparison '{consuming.Name}'. A field inside a comparison produces no " +
                    "signal of its own — the comparison emits one signal for the whole group — so the " +
                    "veto would never fire. Take it out of the comparison, or drop the Exclusive role.");
        }

        // The memo's acceptance criterion, enforced by the system rather than remembered by us:
        // a single rare descriptive agreement must not on its own exceed the merge threshold.
        // Load-time rather than a test, because a test only protects the profiles we ship.
        foreach (var evidenceField in fields.Where(f => f.Evidence is not null))
        {
            var cap = evidenceField.Evidence!.MaxAgreementBits;

            if (cap is null && !evidenceField.Roles.HasFlag(FieldRole.Identifier))
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{evidenceField.Name}' declares evidence with no " +
                    "maxAgreementBits. An uncapped field can carry a merge on its own, which is only " +
                    "appropriate for a verified identifier — declare the identifier role, or set a cap.");

            if (cap is { } bits && bits >= auto)
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{evidenceField.Name}' has maxAgreementBits {bits}, " +
                    $"which is not below autoMatchThreshold {auto}. A single agreement on one " +
                    "descriptive field would reach the auto-merge band unaided.");
        }

        // Optional (absent -> 0.75, preserving Milestone 27's default). Range-validated only; no
        // constraint relative to reviewThreshold (a free tuning knob — below reviewThreshold it
        // promotes strongly-evidenced sub-threshold pairs into review).
        var reviewFloorGate = document.ReviewFloorGate ?? 0.75;
        RequireRange(reviewFloorGate, "reviewFloorGate", source);

        // Optional corroboration gate for the identifier floor (absent -> 0.35, the measured
        // default). Range-validated only; it is deliberately unconstrained relative to the
        // thresholds — 0 restores the unconditional floor, higher values demand more
        // corroboration before a matching identifier may promote a pair to auto.
        var identifierFloorGate = document.IdentifierFloorGate ?? 0.35;
        RequireRange(identifierFloorGate, "identifierFloorGate", source);

        // Optional suppression threshold (2b). Absent -> path defaults (indexed: MaxCandidates;
        // linear: no suppression). Validated only for a sane lower bound.
        if (document.MaxBlockSize is { } maxBlockSize && maxBlockSize < 1)
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' value 'maxBlockSize' ({maxBlockSize}) must be at least 1.");

        // Region used to read phone numbers written without a country code. Validated as a shape
        // (two letters) rather than against a region list: libphonenumber owns that list, and an
        // unknown-but-well-formed code fails closed — the number stays un-normalized rather than
        // being assigned to the wrong country.
        // Parsed strictly rather than defaulted on a typo: silently reading a DayFirst feed as
        // MonthFirst mislabels every date before the thirteenth of a month and reports nothing.
        var dateOrder = DateFieldOrder.MonthFirst;
        if (document.DefaultDateOrder is { } orderText
            && !Enum.TryParse(orderText, ignoreCase: true, out dateOrder))
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' value 'defaultDateOrder' ('{orderText}') must be " +
                $"'{nameof(DateFieldOrder.MonthFirst)}' or '{nameof(DateFieldOrder.DayFirst)}'.");

        var phoneRegion = document.DefaultPhoneRegion ?? FieldNormalizer.DefaultPhoneRegion;
        if (phoneRegion.Length != 2 || !phoneRegion.All(char.IsAsciiLetterUpper))
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' value 'defaultPhoneRegion' ('{phoneRegion}') must be a " +
                "two-letter uppercase ISO 3166-1 region code, for example 'US' or 'GB'.");

        // Optional cohesion floor. Absent -> null, off (stage 1a ships with nothing moving; see
        // MatchingProfile.MinClusterCohesion). Validated only when present — no default is
        // substituted, mirroring maxAutoClusterSize below. It is a rate, so unlike
        // reviewFloorGate/identifierFloorGate it must additionally reject NaN/Infinity:
        // RequireRange's < / > comparisons let NaN through silently (every comparison against
        // NaN is false).
        if (document.MinClusterCohesion is { } minClusterCohesion &&
            (double.IsNaN(minClusterCohesion) || double.IsInfinity(minClusterCohesion) || minClusterCohesion is < 0.0 or > 1.0))
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' value 'minClusterCohesion' ({minClusterCohesion}) must be a finite number in [0, 1].");

        // Optional cluster-size backstop (absent -> null, off). A cluster cannot be smaller than
        // 2 records, so a limit below that would block every merge rather than bound the large ones.
        if (document.MaxAutoClusterSize is { } maxAutoClusterSize && maxAutoClusterSize < 2)
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' value 'maxAutoClusterSize' ({maxAutoClusterSize}) must be at least 2.");

        return new MatchingProfile
        {
            ContentType = contentType,
            Fields = fields,
            Comparisons = comparisons,
            NormalizationStrategy = normalization,
            BlockingStrategies = blocking,
            CandidateRetrievalStrategy = retrieval,
            SimilarityStrategy = similarity,
            ScoringStrategy = scoring,
            DecisionStrategy = decision,
            ClusteringStrategy = clustering,
            AutoMatchThreshold = auto,
            ReviewThreshold = review,
            ReviewFloorGate = reviewFloorGate,
            IdentifierFloorGate = identifierFloorGate,
            MaxBlockSize = document.MaxBlockSize,
            DefaultPhoneRegion = phoneRegion,
            DefaultDateOrder = dateOrder,
            RarityExemptValues = document.RarityExemptValues ?? [],
            MinClusterCohesion = document.MinClusterCohesion,
            MaxAutoClusterSize = document.MaxAutoClusterSize
        };
    }

    private static ProfileField BuildField(MatchingProfileFieldDocument field, IStrategyRegistry registry, string source)
    {
        var name = Require(field.Name, "field.name", source);

        if (!Enum.TryParse<SemanticFieldType>(field.SemanticType, ignoreCase: true, out var semanticType))
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' field '{name}' has unknown semanticType '{field.SemanticType}'.");

        var roles = FieldRole.None;
        foreach (var role in field.Roles ?? [])
        {
            if (!Enum.TryParse<FieldRole>(role, ignoreCase: true, out var parsed))
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{name}' has unknown role '{role}'.");
            roles |= parsed;
        }

        if (field.SimilarityEvaluator is not null)
            RequireRegistered(registry.Evaluators, field.SimilarityEvaluator, "similarity evaluator", source);

        // Weights divide the weighted average, so a negative or non-finite one does not merely
        // skew the score, it breaks the arithmetic: a negative weight can push a score above 1
        // and a NaN weight makes every comparison against a threshold false, landing the pair
        // silently in no-match. Zero is rejected too — a field that contributes nothing should
        // be removed from the profile, not weighted out of it, so the profile keeps saying what
        // it means.
        var weight = field.Weight ?? 1.0;
        if (double.IsNaN(weight) || double.IsInfinity(weight) || weight <= 0)
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' field '{name}' has weight {weight}; it must be a finite number " +
                "greater than zero. Remove the field rather than giving it zero weight.");

        FieldEvidence? evidence = null;
        if (field.Evidence is { } e)
        {
            if (e.SameEntityAgreement is not { } m || e.ChanceAgreement is not { } u)
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{name}' declares evidence but is missing " +
                    "sameEntityAgreement or chanceAgreement; both are required.");
            try
            {
                evidence = new FieldEvidence
                {
                    SameEntityAgreement = m,
                    ChanceAgreement = u,
                    MaxAgreementBits = e.MaxAgreementBits
                };
                _ = evidence.AgreementBits;   // forces the lazy m > u check at LOAD time
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
            {
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' field '{name}' has invalid evidence: {ReasonOf(ex)}");
            }
        }

        return new ProfileField
        {
            Name = name,
            SemanticType = semanticType,
            Roles = roles,
            SimilarityEvaluator = field.SimilarityEvaluator,
            Weight = weight,
            EvaluatorOptions = field.EvaluatorOptions,
            Evidence = evidence,
            AliasGroup = field.AliasGroup,
            NullEquivalents = field.NullEquivalents,
            SourceField = field.SourceField,
            Extractor = field.Extractor
        };
    }

    /// <summary>
    /// Builds and validates the profile's comparisons. Every rule here exists because breaking it
    /// produces a profile that scores rather than fails: an unreachable level, a fact counted
    /// twice, or a ladder a pair can fall off the end of.
    /// </summary>
    private static List<ProfileComparison> BuildComparisons(
        MatchingProfileDocument document, List<ProfileField> fields, string source)
    {
        if (document.Comparisons is null || document.Comparisons.Count == 0)
            return [];

        var fieldNames = new HashSet<string>(fields.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var claimedFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var comparisons = new List<ProfileComparison>();

        foreach (var doc in document.Comparisons)
        {
            var name = Require(doc.Name, "comparison name", source);

            if (fieldNames.Contains(name))
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' comparison '{name}' has the same name as a field. " +
                    "The scorer resolves a signal by name and would price the comparison as that field.");
            if (!seenNames.Add(name))
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' declares comparison '{name}' more than once.");

            var members = doc.Fields ?? [];
            if (members.Count == 0)
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' comparison '{name}' declares no fields.");

            foreach (var member in members)
            {
                if (!fieldNames.Contains(member))
                    throw new MatchingProfileConfigException(
                        $"Matching profile '{source}' comparison '{name}' names field '{member}', " +
                        "which the profile does not declare.");

                // One fact, one contribution: a field scored by two comparisons is counted twice,
                // which is the exact defect comparisons exist to remove.
                if (!claimedFields.TryAdd(member, name))
                    throw new MatchingProfileConfigException(
                        $"Matching profile '{source}' field '{member}' belongs to both comparison " +
                        $"'{claimedFields[member]}' and '{name}'. A field belongs to at most one.");

                var declared = fields.First(f => string.Equals(f.Name, member, StringComparison.OrdinalIgnoreCase));
                if (declared.AliasGroup is not null)
                    throw new MatchingProfileConfigException(
                        $"Matching profile '{source}' field '{member}' is in comparison '{name}' and " +
                        $"also in alias group '{declared.AliasGroup}'. Both exist to make one fact " +
                        "contribute once; using them together counts it through two mechanisms.");
            }

            var levelDocs = doc.Levels ?? [];
            if (levelDocs.Count < 2)
                throw new MatchingProfileConfigException(
                    $"Matching profile '{source}' comparison '{name}' declares {levelDocs.Count} level(s). " +
                    "A comparison needs at least two: one or more that match, and a final catch-all.");

            var memberSet = new HashSet<string>(members, StringComparer.OrdinalIgnoreCase);
            var seenLevels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var levels = new List<ComparisonLevel>();

            for (var i = 0; i < levelDocs.Count; i++)
            {
                var levelDoc = levelDocs[i];
                var levelName = Require(levelDoc.Name, $"level name in comparison '{name}'", source);
                if (!seenLevels.Add(levelName))
                    throw new MatchingProfileConfigException(
                        $"Matching profile '{source}' comparison '{name}' declares level '{levelName}' " +
                        "more than once. Levels are resolved by name when scoring.");

                var requirements = (levelDoc.Requirements ?? [])
                    .Select(r => new LevelRequirement
                    {
                        Field = Require(r.Field, $"requirement field in level '{levelName}'", source),
                        MinSimilarity = r.MinSimilarity ?? 1.0
                    })
                    .ToList();

                var isLast = i == levelDocs.Count - 1;
                if (isLast && requirements.Count > 0)
                    throw new MatchingProfileConfigException(
                        $"Matching profile '{source}' comparison '{name}' ends with level '{levelName}', " +
                        "which has requirements. The last level must have none so that every pair the " +
                        "comparison evaluates lands somewhere.");
                if (!isLast && requirements.Count == 0)
                    throw new MatchingProfileConfigException(
                        $"Matching profile '{source}' comparison '{name}' level '{levelName}' has no " +
                        "requirements but is not last, so it always matches and every level below it " +
                        "is unreachable.");

                foreach (var requirement in requirements)
                    if (!memberSet.Contains(requirement.Field))
                        throw new MatchingProfileConfigException(
                            $"Matching profile '{source}' comparison '{name}' level '{levelName}' requires " +
                            $"field '{requirement.Field}', which is not among the comparison's fields.");

                if (levelDoc.Evidence is not { SameEntityRate: { } m, ChanceRate: { } u })
                    throw new MatchingProfileConfigException(
                        $"Matching profile '{source}' comparison '{name}' level '{levelName}' is missing " +
                        "evidence; sameEntityRate and chanceRate are both required on every level.");

                LevelEvidence evidence;
                try
                {
                    evidence = new LevelEvidence
                    {
                        SameEntityRate = m,
                        ChanceRate = u,
                        MaxBits = levelDoc.Evidence.MaxBits
                    };
                }
                catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
                {
                    throw new MatchingProfileConfigException(
                        $"Matching profile '{source}' comparison '{name}' level '{levelName}' has invalid " +
                        $"evidence: {ReasonOf(ex)}");
                }

                // Same rule as a field's agreement cap, for the same reason: nothing that scores
                // positive may be able to carry a merge on its own. A level scoring negative needs
                // no cap, because disagreement never carries one.
                if (evidence.Bits > 0 && evidence.MaxBits is null)
                    throw new MatchingProfileConfigException(
                        $"Matching profile '{source}' comparison '{name}' level '{levelName}' scores " +
                        $"{evidence.Bits:0.###} bits but declares no maxBits. A level that scores positive " +
                        "must declare a ceiling.");

                levels.Add(new ComparisonLevel
                {
                    Name = levelName,
                    Requirements = requirements,
                    Evidence = evidence
                });
            }

            comparisons.Add(new ProfileComparison { Name = name, Fields = members, Levels = levels });
        }

        return comparisons;
    }

    /// <summary>
    /// The explanatory half of an argument exception, without the trailing "(Parameter 'x')"
    /// the runtime appends — that parameter name is an implementation detail here, and the
    /// caller is editing JSON keys rather than calling a constructor.
    /// </summary>
    private static string ReasonOf(Exception ex)
    {
        var message = ex.Message;
        var marker = message.IndexOf(" (Parameter", StringComparison.Ordinal);
        return marker < 0 ? message : message[..marker];
    }

    private static void RequireRegistered<T>(IReadOnlyDictionary<string, T> registered, string name, string kind, string source)
    {
        if (!registered.ContainsKey(name))
            throw new MatchingProfileConfigException(
                $"Matching profile '{source}' references unknown {kind} '{name}'. Registered: {string.Join(", ", registered.Keys.Order(StringComparer.Ordinal))}.");
    }

    private static void RequireRange(double value, string field, string source)
    {
        if (value is < 0.0 or > 1.0)
            throw new MatchingProfileConfigException($"Matching profile '{source}' value '{field}' ({value}) must be in [0, 1].");
    }

    private static string Require(string? value, string field, string source)
        => string.IsNullOrWhiteSpace(value)
            ? throw new MatchingProfileConfigException($"Matching profile '{source}' is missing required value '{field}'.")
            : value;

    private static IReadOnlyList<string> RequireList(List<string>? value, string field, string source)
        => value is null || value.Count == 0
            ? throw new MatchingProfileConfigException($"Matching profile '{source}' is missing required list '{field}'.")
            : value;

    private static double RequireDouble(double? value, string field, string source)
        => value ?? throw new MatchingProfileConfigException($"Matching profile '{source}' is missing required value '{field}'.");
}
