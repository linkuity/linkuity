using System.Globalization;
using CsvHelper;
using CsvHelper.Configuration;
using Linkuity.Cli;

namespace Linkuity.Cli.Tests;

// Parity gate: drives each real sample under samples/ through `linkuity run` with the native
// matcher and asserts the cluster outcomes the (now-removed) Python pytest suite pinned. This
// proves no example/tutorial lesson was lost in the native rewrite, and is the tuning gate for
// the batch match cut (the profile's configured auto-match threshold).
public sealed class SampleScenarioTests : IDisposable
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), $"linkuity-samples-{Guid.NewGuid():N}");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "samples")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate repo root containing samples/.");
    }

    // Returns cluster membership as a set of id-sets, reading golden-records.csv member_ids.
    private async Task<List<HashSet<string>>> RunSampleAsync(string sampleDir, string? profileOverridePath = null)
    {
        var root = RepoRoot();
        var dir = Path.Combine(root, "samples", sampleDir);
        var input = Path.Combine(dir, "sample.csv");
        var profile = profileOverridePath ?? Directory.GetFiles(dir, "*.profile.json").Single();
        var mergeFiles = Directory.GetFiles(dir, "*.merge.json");
        var output = Path.Combine(_work, sampleDir);

        var args = new List<string> { "run", "--input", input, "--profile", profile, "--output", output };
        if (mergeFiles.Length == 1) { args.Add("--merge-policy"); args.Add(mergeFiles[0]); }

        var runner = new LocalBatchRunner();
        var exit = await runner.RunAsync(args.ToArray(), CancellationToken.None);
        Assert.Equal(0, exit);

        var golden = Path.Combine(output, "golden-records.csv");
        using var reader = new StreamReader(golden);
        using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture));
        var clusters = new List<HashSet<string>>();
        csv.Read(); csv.ReadHeader();
        while (csv.Read())
        {
            var members = (csv.GetField("member_ids") ?? "")
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            clusters.Add(new HashSet<string>(members));
        }
        return clusters;
    }

    private static bool SameCluster(List<HashSet<string>> clusters, params string[] ids) =>
        clusters.Any(c => ids.All(c.Contains));

    private static bool SeparateClusters(List<HashSet<string>> clusters, string a, string b) =>
        !clusters.Any(c => c.Contains(a) && c.Contains(b));

    [Theory]
    [InlineData("crm-010", "mkt-011")]
    [InlineData("crm-030", "sup-031", "bil-032")]
    [InlineData("crm-050", "mkt-051", "sup-052", "bil-053")]
    [InlineData("crm-080", "crm-081", "sup-082", "mkt-083", "mkt-084")]
    public async Task PeopleMultiSource_ExpectedClustersFormOneComponent(params string[] members)
    {
        var clusters = await RunSampleAsync("people-multi-source");
        Assert.True(SameCluster(clusters, members), $"Expected {string.Join(",", members)} in one cluster.");
    }

    [Fact]
    public async Task PeopleMultiSource_SingletonsStaySeparate()
    {
        var clusters = await RunSampleAsync("people-multi-source");
        Assert.True(SeparateClusters(clusters, "crm-001", "mkt-002"));
    }

    [Fact]
    public async Task PhoneNoise_BrothersStaySeparateWithBirthdayExclusive()
    {
        // Production config: phone is ON (a shared household landline that on its own would floor
        // the brothers to a merge), but date_of_birth is declared Exclusive — so their differing
        // birthdays veto the merge. This is the precise F56 fix: it keeps phone's evidence instead
        // of throwing it away, and stays correct. Emma/Frank/Iris still merge (they share a birthday).
        var clusters = await RunSampleAsync("people-phone-noise");
        Assert.True(SeparateClusters(clusters, "crm-001", "crm-002"),
            "With birthday exclusive, the brothers' differing DOB vetoes the merge even with phone on.");
        Assert.True(SameCluster(clusters, "crm-010", "mkt-011"),
            "Legitimate duplicates that agree on birthday must still merge with phone on.");
    }

    [Fact]
    public async Task PhoneNoise_BrothersMergeWhenBirthdayNotExclusive()
    {
        // Contrast: remove the Exclusive role from date_of_birth (phone still on) and the shared
        // household phone floors the brothers to a false merge. This isolates the exclusive
        // declaration — not phone's roles — as what holds the brothers apart.
        var clusters = await RunSampleAsync("people-phone-noise", WriteBirthdayNonExclusiveProfile());
        Assert.True(SameCluster(clusters, "crm-001", "crm-002"),
            "Without birthday exclusive, the shared phone floors the brothers into one cluster.");
    }

    [Fact]
    public async Task OrgNameNoise_AcmesStaySeparateWithDomain()
    {
        var clusters = await RunSampleAsync("organizations-name-noise");
        Assert.True(SeparateClusters(clusters, "crm-001", "mkt-002"),
            "With domain_name in matching, the near-twin Acmes must stay separate.");
    }

    [Fact]
    public async Task OrgNameNoise_AmpersandVariantsCluster()
    {
        var clusters = await RunSampleAsync("organizations-name-noise");
        Assert.True(SameCluster(clusters, "crm-010", "mkt-011", "sup-012"),
            "Ampersand/`and`/nothing variants of the same firm must cluster.");
    }

    [Theory]
    [InlineData("crm-010", "mkt-011")]
    [InlineData("crm-050", "mkt-051", "sup-052", "fin-053")]
    [InlineData("crm-060", "mkt-061", "sup-062", "fin-063")]
    [InlineData("crm-080", "crm-081", "sup-082", "mkt-083", "mkt-084")]
    public async Task OrgMultiSource_ExpectedClustersFormOneComponent(params string[] members)
    {
        var clusters = await RunSampleAsync("organizations-multi-source");
        Assert.True(SameCluster(clusters, members), $"Expected {string.Join(",", members)} in one cluster.");
    }

    [Fact]
    public async Task OrgMultiSource_SingletonsStaySeparate()
    {
        var clusters = await RunSampleAsync("organizations-multi-source");
        Assert.True(SeparateClusters(clusters, "crm-001", "mkt-002"));
    }

    [Fact]
    public async Task Location_SameVenueClusters_DifferentLocationsStaySeparate()
    {
        var clusters = await RunSampleAsync("location");
        Assert.Equal(3, clusters.Count);
        Assert.True(SameCluster(clusters, "goog-001", "yelp-002", "pos-003"));   // one venue, three sources
        Assert.True(SameCluster(clusters, "goog-004", "yelp-005"));              // second venue
        Assert.True(SeparateClusters(clusters, "goog-001", "goog-004"));         // same chain+domain, different venue
    }

    [Fact]
    public async Task OrgMultiSource_BuiltInProfileByName_MatchesFileProfile()
    {
        var clusters = await RunSampleAsync("organizations-multi-source", profileOverridePath: "organization");
        Assert.True(SameCluster(clusters, "crm-050", "mkt-051", "sup-052", "fin-053"));
        Assert.True(SeparateClusters(clusters, "crm-001", "mkt-002"));
    }

    [Fact]
    public async Task OrgExclusivity_UnrelatedTenantsStaySeparateWithRegistrationExclusive()
    {
        // Production config: phone is ON (a serviced-office reception line shared by unrelated
        // tenants, which on its own would floor two different companies to a merge), but
        // registration_number is declared Exclusive — so their differing registrations veto the
        // merge. This keeps phone's evidence and stays correct: Acme still merges on its agreeing
        // registration despite name noise, and Initech merges across two registration formats that
        // normalize equal.
        var clusters = await RunSampleAsync("organizations-exclusivity");
        Assert.True(SeparateClusters(clusters, "crm-001", "crm-002"),
            "With registration exclusive, two unrelated tenants sharing a reception phone stay apart.");
        Assert.True(SameCluster(clusters, "crm-010", "mkt-011"),
            "Legitimate duplicates that agree on registration must still merge, name noise and all.");
        Assert.True(SameCluster(clusters, "crm-030", "mkt-031"),
            "Two registration-number formats that normalize equal must merge.");
    }

    [Fact]
    public async Task OrgExclusivity_UnrelatedTenantsMergeWhenRegistrationNotExclusive()
    {
        // Contrast: remove the Exclusive role from registration_number (phone still on) and the
        // shared serviced-office reception phone floors the two unrelated tenants to a false merge.
        // This isolates the exclusive declaration — not phone's roles — as what holds them apart.
        var clusters = await RunSampleAsync("organizations-exclusivity", WriteRegistrationNonExclusiveProfile());
        Assert.True(SameCluster(clusters, "crm-001", "crm-002"),
            "Without registration exclusive, the shared reception phone floors the two tenants into one cluster.");
    }

    // Derives the contrast profile by removing only the Exclusive role from registration_number,
    // leaving phone on. The literal targets registration_number alone (no other field carries the
    // Exclusive role), so the Replace cannot touch another field.
    private string WriteRegistrationNonExclusiveProfile()
    {
        var root = RepoRoot();
        var original = File.ReadAllText(Path.Combine(root, "samples", "organizations-exclusivity", "organizations-exclusivity.profile.json"));
        var modified = original.Replace(
            "[\"Matchable\",\"Blocking\",\"Identifier\",\"Exclusive\"]",
            "[\"Matchable\",\"Blocking\",\"Identifier\"]");
        Assert.NotEqual(original, modified); // guards against a silent no-op Replace
        Directory.CreateDirectory(_work);
        var path = Path.Combine(_work, "registration-non-exclusive.profile.json");
        File.WriteAllText(path, modified);
        return path;
    }

    // Derives the contrast profile by removing only the Exclusive role from date_of_birth,
    // leaving phone on. The literal targets date_of_birth alone (phone's roles carry no
    // Exclusive), so the Replace cannot touch another field.
    private string WriteBirthdayNonExclusiveProfile()
    {
        var root = RepoRoot();
        var original = File.ReadAllText(Path.Combine(root, "samples", "people-phone-noise", "people-phone-noise.profile.json"));
        var modified = original.Replace(
            "[\"Matchable\",\"Blocking\",\"Identifier\",\"Exclusive\"]",
            "[\"Matchable\",\"Blocking\",\"Identifier\"]");
        Assert.NotEqual(original, modified); // guards against a silent no-op Replace
        Directory.CreateDirectory(_work);
        var path = Path.Combine(_work, "birthday-non-exclusive.profile.json");
        File.WriteAllText(path, modified);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, recursive: true);
    }
}
