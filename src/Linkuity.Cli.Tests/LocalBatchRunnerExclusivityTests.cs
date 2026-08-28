using Linkuity.Cli;
using Linkuity.Infrastructure.Local;

namespace Linkuity.Cli.Tests;

/// <summary>
/// F56, the durable path's report. The resolver counts violations and both stores persist them,
/// but nothing in the product reads that table — so unless the count is printed on the ingest
/// that created it, a violating grouping is recorded where no operator will ever meet it. This
/// drives the real CLI end to end for that reason: the count reaching
/// <c>IncrementalIngestResult</c> is already covered a layer down, and is not the gap.
///
/// The fixture is the bridge in its smallest form. All three records share a name so every pair
/// is a candidate; a and c carry conflicting national_ids, b carries none and bridges them.
/// </summary>
public sealed class LocalBatchRunnerExclusivityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"linkuity-cli-f56-{Guid.NewGuid():N}");

    private const string ExclusiveProfileJson = """
    {
      "contentType": "person",
      "fields": [
        { "name": "source",      "semanticType": "SourceIdentifier", "roles": [] },
        { "name": "full_name",   "semanticType": "FullName",         "roles": ["Searchable","Matchable","Blocking"], "similarityEvaluator": "exact", "weight": 4.0 },
        { "name": "national_id", "semanticType": "SourceIdentifier", "roles": ["Matchable","Exclusive"],             "similarityEvaluator": "exact", "weight": 1.0 }
      ],
      "normalizationStrategy": "identity",
      "blockingStrategies": ["exact-value", "token-name"],
      "candidateRetrievalStrategy": "linear",
      "similarityStrategy": "field-weighted",
      "scoringStrategy": "identifier-weighted",
      "decisionStrategy": "threshold",
      "clusteringStrategy": "union-find",
      "autoMatchThreshold": 0.90,
      "reviewThreshold": 0.75
    }
    """;

    private static async Task<(int Exit, string Out)> RunAsync(params string[] args)
    {
        var stdout = new StringWriter();
        var origOut = Console.Out;
        Console.SetOut(stdout);
        try
        {
            var exit = await new LocalBatchRunner().RunAsync(args, CancellationToken.None);
            return (exit, stdout.ToString());
        }
        finally
        {
            Console.SetOut(origOut);
        }
    }

    private async Task<string> IngestAsync(string csv)
    {
        Directory.CreateDirectory(_root);
        var metadataPath = Path.Combine(_root, "metadata.json");
        var profilePath = Path.Combine(_root, "person.profile.json");
        await File.WriteAllTextAsync(profilePath, ExclusiveProfileJson);
        var inputPath = Path.Combine(_root, "input.csv");
        await File.WriteAllTextAsync(inputPath, csv);

        Assert.Equal(0, (await RunAsync(
            "project", "create", "--metadata", metadataPath, "--name", "MDM", "--content-type", "person")).Exit);
        var store = new FileMetadataStore(new FileMetadataStoreOptions { DatabasePath = metadataPath });
        var project = Assert.Single(await store.ListProjectsAsync(CancellationToken.None));

        Assert.Equal(0, (await RunAsync(
            "source", "create", "--metadata", metadataPath, "--project-id", project.Id.ToString(), "--name", "Import")).Exit);
        var source = Assert.Single(await store.ListSourcesAsync(project.Id, CancellationToken.None));

        Assert.Equal(0, (await RunAsync(
            "batch", "create", "--metadata", metadataPath, "--project-id", project.Id.ToString(),
            "--source-id", source.Id.ToString(), "--record-count", "3")).Exit);
        var batch = (await store.ListIngestBatchesAsync(project.Id, CancellationToken.None))[0];

        var (exit, output) = await RunAsync(
            "ingest-incremental", "--metadata", metadataPath, "--project-id", project.Id.ToString(),
            "--source-id", source.Id.ToString(), "--batch-id", batch.Id.ToString(),
            "--input", inputPath, "--profiles", profilePath);
        Assert.Equal(0, exit);
        return output;
    }

    [Fact]
    public async Task IngestIncremental_PrintsTheViolationItJustCreated()
    {
        var output = await IngestAsync(
            "id,source,full_name,national_id\n" +
            "a,CRM,Jane Smith,AB111\n" +
            "b,CRM,Jane Smith,\n" +
            "c,CRM,Jane Smith,ZZ999\n");

        Assert.Contains("Exclusivity violations: 1", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Printed unconditionally, including the zero, for the same reason the other five ingest
    /// counters are: a line that appears only on failure leaves the operator unable to tell a
    /// clean ingest from one where the check never ran. Zero is the honest answer for every
    /// profile declaring no exclusive field, which is all the shipped ones.
    /// </summary>
    [Fact]
    public async Task AConsistentIngestPrintsZero()
    {
        var output = await IngestAsync(
            "id,source,full_name,national_id\n" +
            "a,CRM,Jane Smith,AB111\n" +
            "b,CRM,Jane Smith,\n" +
            "c,CRM,Jane Smith,AB111\n");

        Assert.Contains("Exclusivity violations: 0", output, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
