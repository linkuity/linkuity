using Linkuity.Cli;
using Linkuity.Infrastructure.Local;

namespace Linkuity.Cli.Tests;

/// <summary>
/// Closes a defect parked during the F6 review: the `RecordsCorrected` counter is tested at
/// every layer beneath the print statement, but nothing exercised the printed line, so a wrong
/// variable or a hardcoded zero at the CLI boundary would have shipped silently.
///
/// Asserts a NON-zero count for that reason — a fixture where the honest answer is zero cannot
/// tell a working counter from one that always prints zero. It also pins "Records added: 0" in
/// the same breath, which is the other half of the same fix: a corrected record is reported as
/// corrected, not double-counted as added too.
/// </summary>
public sealed class LocalBatchRunnerCorrectionOutputTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"linkuity-cli-correction-{Guid.NewGuid():N}");

    public LocalBatchRunnerCorrectionOutputTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { } }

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

    [Fact]
    public async Task IngestIncremental_PrintsTheCorrectionCount()
    {
        var metadataPath = Path.Combine(_dir, "metadata.json");

        Assert.Equal(0, (await RunAsync(
            "project", "create", "--metadata", metadataPath, "--name", "P", "--content-type", "person")).Exit);
        var store = new FileMetadataStore(new FileMetadataStoreOptions { DatabasePath = metadataPath });
        var project = Assert.Single(await store.ListProjectsAsync(CancellationToken.None));
        var source = await store.CreateSourceAsync(project.Id, "CRM", DateTimeOffset.UtcNow, CancellationToken.None);

        async Task<string> IngestAsync(string fileName, string csv)
        {
            var input = Path.Combine(_dir, fileName);
            await File.WriteAllTextAsync(input, csv);
            var batch = await store.CreateIngestBatchAsync(
                project.Id, source.Id, jobId: null, 1, DateTimeOffset.UtcNow, CancellationToken.None);
            var (exit, output) = await RunAsync(
                "ingest-incremental", "--metadata", metadataPath, "--project-id", project.Id.ToString(),
                "--source-id", source.Id.ToString(), "--batch-id", batch.Id.ToString(), "--input", input);
            Assert.Equal(0, exit);
            return output;
        }

        var first = await IngestAsync("seed.csv",
            "id,name,email,phone\n" +
            "r1,Alice Smith,alice@example.com,111\n");
        Assert.Contains("Records added: 1", first, StringComparison.Ordinal);
        Assert.Contains("Records corrected: 0", first, StringComparison.Ordinal);

        // Same source record id, changed phone — a correction, not a new record.
        var second = await IngestAsync("correction.csv",
            "id,name,email,phone\n" +
            "r1,Alice Smith,alice@example.com,999\n");

        Assert.Contains("Records corrected: 1", second, StringComparison.Ordinal);
        Assert.Contains("Records added: 0", second, StringComparison.Ordinal);
    }
}
