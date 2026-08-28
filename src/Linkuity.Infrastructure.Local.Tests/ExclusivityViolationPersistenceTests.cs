using System.Text.Json;
using Linkuity.Core.Models;
using Linkuity.Infrastructure.Local;
using Linkuity.Matching;
using Linkuity.Matching.Profiles;

namespace Linkuity.Infrastructure.Local.Tests;

/// <summary>
/// F56. Proves an exclusivity violation survives to durable storage, through the real
/// ingest path rather than by inspecting a MutationSet.
///
/// This gap is worth closing deliberately: no test anywhere verified that a
/// ClusterDissolutionEvent persists either — only that its table exists. A store that
/// silently drops an audit row looks exactly like a store with nothing to report, and the
/// resolver tests pass either way because they stop at the MutationSet. That is the one
/// failure this class exists to make impossible.
/// </summary>
public sealed class ExclusivityViolationPersistenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"linkuity-excl-{Guid.NewGuid():N}");

    /// <summary>A person profile whose national_id is exclusive. The built-ins declare none.</summary>
    private sealed class ExclusiveProfileProvider : IMatchingProfileProvider
    {
        public MatchingProfile GetProfile(string contentType) =>
            new()
            {
                ContentType = contentType,
                Fields =
                [
                    new ProfileField
                    {
                        Name = "full_name",
                        SemanticType = SemanticFieldType.FullName,
                        Roles = FieldRole.Matchable | FieldRole.Blocking | FieldRole.Identifier,
                        SimilarityEvaluator = "exact",
                        Weight = 4.0
                    },
                    new ProfileField
                    {
                        Name = "national_id",
                        SemanticType = SemanticFieldType.SourceIdentifier,
                        Roles = FieldRole.Matchable | FieldRole.Exclusive,
                        SimilarityEvaluator = "exact",
                        Weight = 1.0
                    }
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

        public bool TryGetProfile(string contentType, out MatchingProfile? profile)
        {
            profile = GetProfile(contentType);
            return true;
        }
    }

    private FileMetadataStore CreateStore()
    {
        Directory.CreateDirectory(_root);
        return new FileMetadataStore(
            new FileMetadataStoreOptions { DatabasePath = Path.Combine(_root, "metadata.json") },
            engine: MatchingDefaults.CreateEngine(),
            profileProvider: new ExclusiveProfileProvider(),
            indexedRetrieval: null);
    }

    private static EntityRecord Record(Guid projectId, Guid sourceId, Guid batchId, string id, string? nationalId)
    {
        var fields = new Dictionary<string, string> { ["full_name"] = "Jane Smith" };
        if (nationalId is not null) fields["national_id"] = nationalId;

        return new EntityRecord
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            SourceId = sourceId,
            IngestBatchId = batchId,
            SourceRecordId = id,
            Fields = fields,
            CreatedAt = DateTimeOffset.UtcNow
        };
    }

    private async Task<(Guid ProjectId, Guid SourceId, Guid BatchId, FileMetadataStore Store)> SetUpAsync()
    {
        var store = CreateStore();
        var now = DateTimeOffset.UtcNow;
        var project = await store.CreateProjectAsync("MDM", "person", null, now);
        var source = await store.CreateSourceAsync(project.Id, "CRM", now);
        var batch = await store.CreateIngestBatchAsync(project.Id, source.Id, Guid.NewGuid(), 3, now);
        return (project.Id, source.Id, batch.Id, store);
    }

    /// <summary>Reads the violations straight out of the on-disk database.</summary>
    private JsonElement[] PersistedViolations()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "metadata.json")));
        return doc.RootElement.TryGetProperty("ClusterExclusivityViolations", out var arr)
            ? arr.EnumerateArray().Select(e => e.Clone()).ToArray()
            : doc.RootElement.TryGetProperty("clusterExclusivityViolations", out var camel)
                ? camel.EnumerateArray().Select(e => e.Clone()).ToArray()
                : [];
    }

    [Fact]
    public async Task ABridgedClusterWritesAViolationToDisk()
    {
        var (projectId, sourceId, batchId, store) = await SetUpAsync();

        await store.SaveIncrementalIngestAsync(new IncrementalIngestRequest(
            projectId, sourceId, batchId,
            [
                Record(projectId, sourceId, batchId, "a", "AB111"),
                Record(projectId, sourceId, batchId, "b", null),
                Record(projectId, sourceId, batchId, "c", "ZZ999")
            ],
            AutoMatchThreshold: 0.90, ReviewThreshold: 0.75));

        var violations = PersistedViolations();

        var violation = Assert.Single(violations);
        Assert.Equal("national_id", violation.GetProperty("FieldName").GetString());
        Assert.Equal(projectId, violation.GetProperty("ProjectId").GetGuid());
        Assert.Equal(batchId, violation.GetProperty("IngestBatchId").GetGuid());
        Assert.Equal(3, violation.GetProperty("MemberEntityRecordIds").GetArrayLength());
    }

    /// <summary>
    /// The counterpart. Without it, a persistence bug that wrote nothing at all would be
    /// indistinguishable from correct behaviour on a consistent cluster.
    /// </summary>
    [Fact]
    public async Task AConsistentClusterWritesNothing()
    {
        var (projectId, sourceId, batchId, store) = await SetUpAsync();

        await store.SaveIncrementalIngestAsync(new IncrementalIngestRequest(
            projectId, sourceId, batchId,
            [
                Record(projectId, sourceId, batchId, "a", "AB111"),
                Record(projectId, sourceId, batchId, "b", null),
                Record(projectId, sourceId, batchId, "c", "AB111")
            ],
            AutoMatchThreshold: 0.90, ReviewThreshold: 0.75));

        Assert.Empty(PersistedViolations());
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* a temp directory that outlives the test is not a failure */ }
    }
}
