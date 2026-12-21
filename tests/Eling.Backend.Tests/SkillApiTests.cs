using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CliWrap.Buffered;
using Eling.Backend.Bootstrap;
using Eling.Core.Scope;
using Microsoft.AspNetCore.Builder;

namespace Eling.Backend.Tests;

/// <summary>
/// Integration tests for the skills REST API. Same harness as
/// <see cref="MemoryApiTests"/>: a self-contained host over a throwaway
/// data directory and a throwaway <c>ELING_SKILLS_DIR</c> catalog (set by
/// <see cref="TestAppBuilder.CreateSelfContained"/>), so the tests never
/// touch the real machine catalog. Each test method gets a fresh host.
/// </summary>
[Collection(ElingDataDirCollection.Name)]
public class SkillApiTests : IAsyncLifetime, IDisposable
{
    private readonly string _tempDir;
    private WebApplication? _app;
    private HttpClient? _client;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public SkillApiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "eling-tests-" + Guid.NewGuid().ToString("N")[..8]);
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempDir);

        // Pick a free random port so the test doesn't conflict with the dev backend.
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        _app = TestAppBuilder.CreateSelfContained(dashboardPort: port);
        await _app.StartAsync();
        _client = new HttpClient(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}")
        };
    }

    public async Task DisposeAsync()
    {
        if (_client is not null)
        {
            _client.Dispose();
            _client = null;
        }

        if (_app is not null)
        {
            try { await _app.StopAsync(); }
            catch (Exception ex) { Console.WriteLine($"StopAsync failed during test-host teardown: {ex.Message}"); }
            try { await _app.DisposeAsync(); }
            catch (Exception ex) { Console.WriteLine($"DisposeAsync failed during test-host teardown: {ex.Message}"); }
            _app = null;
        }
    }

    private static void RunGit(string workdir, params string[] arguments)
    {
        // Pin every repository-selecting variable: the test must set up its
        // own repo even when an enclosing hook exported GIT_DIR or GIT_INDEX_FILE.
        var result = CliWrap.Cli.Wrap("git")
            .WithEnvironmentVariables(b => b
                .Set("GIT_DIR", ".git")
                .Set("GIT_WORK_TREE", ".")
                .Set("GIT_INDEX_FILE", null))
            .WithArguments(arguments)
            .WithWorkingDirectory(workdir)
            .WithValidation(CliWrap.CommandResultValidation.None)
            .ExecuteBufferedAsync()
            .GetAwaiter()
            .GetResult();
        Assert.True(result.ExitCode == 0, result.StandardError);
    }

    [Fact]
    public async Task Store_repository_routes_crud_round_trip()
    {
        var client = _client!;
        var repoDir = Path.Combine(_tempDir, "store-repo");
        Directory.CreateDirectory(Path.Combine(repoDir, "skills", "demo"));
        await File.WriteAllTextAsync(
            Path.Combine(repoDir, "skills", "demo", "SKILL.md"),
            "---\nname: demo\ndescription: d\n---\n# demo\n");
        RunGit(repoDir, "init", "-q");
        RunGit(repoDir, "add", ".");
        RunGit(repoDir, "-c", "user.email=test@example.com", "-c", "user.name=Test", "commit", "-q", "-m", "init");

        // An unreachable repository is refused and never saved.
        var invalid = await client.PostAsJsonAsync(
            "/api/skills/store/repositories",
            new { key = "broken", url = Path.Combine(_tempDir, "missing-repo") });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var create = await client.PostAsJsonAsync(
            "/api/skills/store/repositories",
            new { key = "official", url = repoDir });
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);

        var listResponse = await client.GetAsync("/api/skills/store/repositories");
        var items = await listResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(JsonValueKind.Array, items.ValueKind);
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("official", items[0].GetProperty("key").GetString());

        var update = await client.PutAsJsonAsync(
            "/api/skills/store/repositories/official",
            new { key = "official", url = "https://example.com/skills.git", enabled = false });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var delete = await client.DeleteAsync("/api/skills/store/repositories/official");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    [Fact]
    public async Task Store_repository_add_refuses_a_configured_key_before_any_fetch()
    {
        var client = _client!;
        var repoDir = Path.Combine(_tempDir, "store-repo-dup");
        Directory.CreateDirectory(Path.Combine(repoDir, "skills", "demo"));
        await File.WriteAllTextAsync(
            Path.Combine(repoDir, "skills", "demo", "SKILL.md"),
            "---\nname: demo\ndescription: d\n---\n# demo\n");
        RunGit(repoDir, "init", "-q");
        RunGit(repoDir, "add", ".");
        RunGit(repoDir, "-c", "user.email=test@example.com", "-c", "user.name=Test", "commit", "-q", "-m", "init");

        var first = await client.PostAsJsonAsync(
            "/api/skills/store/repositories",
            new { key = "official", url = repoDir });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        // The URL is unreachable: were it fetched first, the answer would be a
        // 400 "could not fetch" instead of the conflict.
        var again = await client.PostAsJsonAsync(
            "/api/skills/store/repositories",
            new { key = "official", url = Path.Combine(_tempDir, "missing-repo") });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Install_rejects_a_non_store_skill()
    {
        var client = EnsureClient();
        var created = await PostSkillAsync(client, new { name = "plain-skill", description = "d", body = "# plain" });
        var id = created.GetProperty("id").GetString();

        var response = await client.PostAsync($"/api/skills/{id}/install", content: null);

        // The skill exists in the catalog, so the occupancy check answers first
        // with a conflict; the "not from the store" validation is the second refusal.
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    public void Dispose()
    {
        TryDeleteDirectory(_tempDir);
        GC.SuppressFinalize(this);
    }

    private HttpClient EnsureClient() =>
        _client ?? throw new InvalidOperationException(
            "Test host failed to initialize before the test method ran.");

    private static string CatalogRoot =>
        Environment.GetEnvironmentVariable(SkillCatalogPaths.SkillsDirEnvironmentVariable)
            ?? throw new InvalidOperationException("ELING_SKILLS_DIR is not set by the test harness.");

    private static string SkillsDirectory => Path.Combine(CatalogRoot, SkillCatalogPaths.SkillsSubdir);

    private static void TryDeleteDirectory(string path, int retries = 5, int delayMs = 200)
    {
        if (!Directory.Exists(path)) return;

        for (var i = 0; i < retries; i++)
        {
            try
            {
                // Git objects are read-only on Windows; clear the attribute or
                // the recursive delete is denied.
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(delayMs);
            }
        }
    }

    private static async Task<JsonElement> PostSkillAsync(HttpClient client, object payload)
    {
        var response = await client.PostAsJsonAsync("/api/skills", payload);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
    }

    [Fact]
    public async Task GetApiSkills_FiltersBySource()
    {
        var client = EnsureClient();
        await PostSkillAsync(client, new { name = "managed-one", description = "d", body = "# one" });

        var managedResponse = await client.GetAsync("/api/skills?source=managed");
        Assert.Equal(HttpStatusCode.OK, managedResponse.StatusCode);
        var managed = await managedResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(1, managed.GetProperty("items").GetArrayLength());

        var otherResponse = await client.GetAsync("/api/skills?source=opencode");
        var other = await otherResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(0, other.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task GetApiSkills_ReturnsItemsAndMetadata()
    {
        var client = EnsureClient();
        await PostSkillAsync(client, new { name = "alpha-skill", description = "first", body = "# alpha\n\nA." });
        await PostSkillAsync(client, new { name = "beta-skill", description = "second", body = "# beta\n\nB." });

        var response = await client.GetAsync("/api/skills?page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(2, body.GetProperty("items").GetArrayLength());
        var metadata = body.GetProperty("metadata");
        Assert.Equal(2, metadata.GetProperty("total").GetInt32());
        Assert.Equal(2, metadata.GetProperty("matching").GetInt32());
        Assert.Equal(10, metadata.GetProperty("limit").GetInt32());
        Assert.Equal(0, metadata.GetProperty("offset").GetInt32());

        // The raw (non-unwrapping) client sees the standard envelope around the list.
        using var raw = new HttpClient { BaseAddress = client.BaseAddress };
        var rawResponse = await raw.GetAsync("/api/skills?page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, rawResponse.StatusCode);
        var envelope = await rawResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("ok", envelope.GetProperty("code").GetString());
        var data = envelope.GetProperty("data");
        Assert.Equal(2, data.GetProperty("items").GetArrayLength());
        Assert.Equal(2, data.GetProperty("metadata").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task GetApiSkills_Total_Matches_Served_Selection()
    {
        var client = EnsureClient();
        await PostSkillAsync(client, new { name = "keep-skill", description = "kept", body = "# keep\n\nK." });
        var doomed = await PostSkillAsync(client, new { name = "doomed-skill", description = "doomed", body = "# doomed\n\nD." });
        var doomedId = doomed.GetProperty("id").GetString()!;

        var deleteResponse = await client.DeleteAsync($"/api/skills/{doomedId}");
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);

        // No filters: total == matching == the rows the client can page through.
        var response = await client.GetAsync("/api/skills");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(1, body.GetProperty("items").GetArrayLength());
        Assert.Equal(1, body.GetProperty("metadata").GetProperty("total").GetInt32());
        Assert.Equal(1, body.GetProperty("metadata").GetProperty("matching").GetInt32());

        // Trash mode widens the selection by exactly the trashed row.
        var withTrash = await client.GetAsync("/api/skills?includeTrashed=true");
        var trashBody = await withTrash.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(2, trashBody.GetProperty("items").GetArrayLength());
        Assert.Equal(2, trashBody.GetProperty("metadata").GetProperty("total").GetInt32());
        Assert.Equal(2, trashBody.GetProperty("metadata").GetProperty("matching").GetInt32());
    }

    [Fact]
    public async Task PostSkill_CreatesAndGetsBack()
    {
        var client = EnsureClient();
        var response = await client.PostAsJsonAsync("/api/skills", new
        {
            name = "created-skill",
            description = "roundtrip",
            body = "# created\n\nBody content here.",
            tags = new[] { "alpha", "beta" }
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var created = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var id = created.GetProperty("id").GetString();
        Assert.False(string.IsNullOrWhiteSpace(id));
        Assert.Equal($"/api/skills/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal("eling", created.GetProperty("origin").GetString());

        var getResponse = await client.GetAsync($"/api/skills/{id}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var skill = await getResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("created-skill", skill.GetProperty("name").GetString());
        Assert.Equal("roundtrip", skill.GetProperty("description").GetString());
        Assert.Equal("# created\n\nBody content here.", skill.GetProperty("body").GetString());
    }

    [Fact]
    public async Task PutSkill_UpdatesDescriptionAndRenameKeepsId()
    {
        var client = EnsureClient();
        var created = await PostSkillAsync(client, new
        {
            name = "original-skill",
            description = "before rename",
            body = "# original\n\nO."
        });
        var id = created.GetProperty("id").GetString()!;

        var putResponse = await client.PutAsJsonAsync($"/api/skills/{id}", new
        {
            name = "renamed-skill",
            description = "after rename"
        });
        Assert.Equal(HttpStatusCode.OK, putResponse.StatusCode);

        var updated = await putResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(id, updated.GetProperty("id").GetString());
        Assert.Equal("renamed-skill", updated.GetProperty("name").GetString());
        Assert.Equal("after rename", updated.GetProperty("description").GetString());

        // The folder moved with the rename.
        Assert.False(Directory.Exists(Path.Combine(SkillsDirectory, "original-skill")));
        Assert.True(File.Exists(Path.Combine(SkillsDirectory, "renamed-skill", "SKILL.md")));

        // GetById still resolves the same id to the renamed skill.
        var getResponse = await client.GetAsync($"/api/skills/{id}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var skill = await getResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("renamed-skill", skill.GetProperty("name").GetString());
        Assert.Equal(id, skill.GetProperty("id").GetString());
    }

    [Fact]
    public async Task PutSkill_ExternalEditsInPlace()
    {
        var client = EnsureClient();
        var folder = Path.Combine(SkillsDirectory, "foreign-skill");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(
            Path.Combine(folder, "SKILL.md"),
            "---\nname: foreign-skill\ndescription: kept description\n---\n# foreign-skill\n\nverbatim body\n");
        var rescan = await client.PostAsync("/api/skills/rescan", null);
        Assert.Equal(HttpStatusCode.OK, rescan.StatusCode);

        var listResponse = await client.GetAsync("/api/skills?origin=external");
        var list = await listResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var externalItem = list.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("name").GetString() == "foreign-skill");
        var id = externalItem.GetProperty("id").GetString()!;

        var putResponse = await client.PutAsJsonAsync(
            $"/api/skills/{id}", new { description = "edited", body = "# edited body" });
        Assert.Equal(HttpStatusCode.OK, putResponse.StatusCode);

        var updated = await putResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("edited", updated.GetProperty("description").GetString());
        Assert.Equal("external", updated.GetProperty("origin").GetString());

        // The foreign file was rewritten in place and stays external.
        var document = await File.ReadAllTextAsync(Path.Combine(folder, "SKILL.md"));
        Assert.Contains("edited", document);
        Assert.Contains("# edited body", document);
        Assert.DoesNotContain("id:", document);
    }

    [Fact]
    public async Task DeleteSkill_External_MovesToTrashThenRestoreBringsItBack()
    {
        var client = EnsureClient();
        await SeedForeignSkillAsync("foreign-delete");
        var rescan = await client.PostAsync("/api/skills/rescan", null);
        Assert.Equal(HttpStatusCode.OK, rescan.StatusCode);

        var listResponse = await client.GetAsync("/api/skills?origin=external");
        var list = await listResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var externalItem = list.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("name").GetString() == "foreign-delete");
        var id = externalItem.GetProperty("id").GetString()!;

        var deleteResponse = await client.DeleteAsync($"/api/skills/{id}");
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);
        var trashed = await deleteResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.True(trashed.GetProperty("trashed").GetBoolean());

        // Gone from the active catalog, visible in trash mode (origin-agnostic).
        var activeList = await client.GetAsync("/api/skills?origin=external");
        var activeItems = (await activeList.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("items").EnumerateArray().ToList();
        Assert.DoesNotContain(activeItems, i => i.GetProperty("name").GetString() == "foreign-delete");

        var trashList = await client.GetAsync("/api/skills?origin=external&includeTrashed=true");
        var trashItems = (await trashList.Content.ReadFromJsonAsync<JsonElement>(JsonOptions))
            .GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(trashItems, i => i.GetProperty("name").GetString() == "foreign-delete");

        // POST restore resurrects the externally-supplied folder untouched.
        var restoreResponse = await client.PostAsync($"/api/skills/{id}/restore", null);
        Assert.Equal(HttpStatusCode.OK, restoreResponse.StatusCode);
        var restored = await restoreResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(id, restored.GetProperty("id").GetString());
        Assert.Equal("foreign-delete", restored.GetProperty("name").GetString());
        Assert.Equal("external", restored.GetProperty("origin").GetString());
        Assert.True(File.Exists(Path.Combine(SkillsDirectory, "foreign-delete", "SKILL.md")));
    }

    [Fact]
    public async Task DeleteSkill_MovesToTrashThenRestoreBringsItBack()
    {
        var client = EnsureClient();
        var created = await PostSkillAsync(client, new
        {
            name = "ephemeral-skill",
            description = "here today",
            body = "# ephemeral\n\nE."
        });
        var id = created.GetProperty("id").GetString()!;

        var deleteResponse = await client.DeleteAsync($"/api/skills/{id}");
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);
        var trashed = await deleteResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.True(trashed.GetProperty("trashed").GetBoolean());

        var getAfterDelete = await client.GetAsync($"/api/skills/{id}");
        Assert.Equal(HttpStatusCode.NotFound, getAfterDelete.StatusCode);

        var restoreResponse = await client.PostAsync($"/api/skills/{id}/restore", null);
        Assert.Equal(HttpStatusCode.OK, restoreResponse.StatusCode);
        var restored = await restoreResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(id, restored.GetProperty("id").GetString());
        Assert.Equal("ephemeral-skill", restored.GetProperty("name").GetString());

        var getAfterRestore = await client.GetAsync($"/api/skills/{id}");
        Assert.Equal(HttpStatusCode.OK, getAfterRestore.StatusCode);
        var skill = await getAfterRestore.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("ephemeral-skill", skill.GetProperty("name").GetString());
    }

    [Fact]
    public async Task PostRescan_IndexesNewExternalSkill()
    {
        var client = EnsureClient();
        await SeedForeignSkillAsync("rescan-external");

        var rescanResponse = await client.PostAsync("/api/skills/rescan", null);
        Assert.Equal(HttpStatusCode.OK, rescanResponse.StatusCode);
        var report = await rescanResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.True(report.TryGetProperty("discovered", out _));
        Assert.True(report.TryGetProperty("external", out _));
        Assert.True(report.TryGetProperty("missing", out _));
        Assert.True(report.TryGetProperty("failed", out _));
        Assert.True(report.TryGetProperty("renamed", out _));

        var listResponse = await client.GetAsync("/api/skills?origin=external");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var list = await listResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var names = list.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("name").GetString())
            .ToList();
        Assert.Contains("rescan-external", names);
    }

    [Fact]
    public async Task PostRescan_Returns_Failure_Details()
    {
        var client = EnsureClient();
        var folder = Path.Combine(SkillsDirectory, "broken-yaml");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(
            Path.Combine(folder, "SKILL.md"),
            "---\ndescription: \"unterminated\n---\nbody text\n");

        var rescanResponse = await client.PostAsync("/api/skills/rescan", null);
        Assert.Equal(HttpStatusCode.OK, rescanResponse.StatusCode);

        var report = await rescanResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(1, report.GetProperty("failed").GetInt32());

        var failures = report.GetProperty("failures");
        Assert.Equal(1, failures.GetArrayLength());
        var failure = failures[0];
        Assert.Equal(Path.GetFullPath(folder), failure.GetProperty("path").GetString());
        var reason = failure.GetProperty("reason").GetString();
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Contains("YAML", reason, StringComparison.OrdinalIgnoreCase);
        Assert.False(report.GetProperty("failuresTruncated").GetBoolean());

        // A clean catalog stays clean: no failures array content, flag clear.
        Directory.Delete(folder, recursive: true);
        var cleanRescan = await client.PostAsync("/api/skills/rescan", null);
        var cleanReport = await cleanRescan.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(0, cleanReport.GetProperty("failed").GetInt32());
        Assert.Equal(0, cleanReport.GetProperty("failures").GetArrayLength());
        Assert.False(cleanReport.GetProperty("failuresTruncated").GetBoolean());
    }

    [Fact]
    public async Task PostAdopt_ExternalSkill_ReturnsOkAndFlipsOrigin()
    {
        var client = EnsureClient();
        await SeedAdoptableForeignSkillAsync("adopt-me");
        var rescan = await client.PostAsync("/api/skills/rescan", null);
        Assert.Equal(HttpStatusCode.OK, rescan.StatusCode);

        var listResponse = await client.GetAsync("/api/skills?origin=external");
        var list = await listResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var externalItem = list.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("name").GetString() == "adopt-me");
        var id = externalItem.GetProperty("id").GetString()!;

        var adoptResponse = await client.PostAsync($"/api/skills/{id}/adopt", null);
        Assert.Equal(HttpStatusCode.OK, adoptResponse.StatusCode);
        var adopted = await adoptResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(id, adopted.GetProperty("id").GetString());
        Assert.Equal("adopt-me", adopted.GetProperty("name").GetString());
        Assert.Equal("eling", adopted.GetProperty("origin").GetString());
        Assert.Equal("kept description", adopted.GetProperty("description").GetString());
        Assert.Contains("verbatim body", adopted.GetProperty("body").GetString());

        // The file keeps its content and gained the Eling frontmatter keys.
        var raw = await File.ReadAllTextAsync(Path.Combine(SkillsDirectory, "adopt-me", "SKILL.md"));
        Assert.Contains("createdAt:", raw);
        Assert.Contains("updatedAt:", raw);
        Assert.Contains("kept description", raw);
        Assert.Contains("verbatim body", raw);

        // After adoption the skill is fully Eling-managed: PUT works.
        var putAfter = await client.PutAsJsonAsync($"/api/skills/{id}", new { description = "now editable" });
        Assert.Equal(HttpStatusCode.OK, putAfter.StatusCode);
    }

    [Fact]
    public async Task PostAdopt_UnparseableForeignSkill_Returns400AndTouchesNothing()
    {
        var client = EnsureClient();
        await SeedForeignSkillAsync("adopt-broken");
        var rescan = await client.PostAsync("/api/skills/rescan", null);
        Assert.Equal(HttpStatusCode.OK, rescan.StatusCode);

        var listResponse = await client.GetAsync("/api/skills?origin=external");
        var list = await listResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var externalItem = list.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("name").GetString() == "adopt-broken");
        var id = externalItem.GetProperty("id").GetString()!;
        var file = Path.Combine(SkillsDirectory, "adopt-broken", "SKILL.md");
        var before = await File.ReadAllTextAsync(file);

        var adoptResponse = await client.PostAsync($"/api/skills/{id}/adopt", null);
        Assert.Equal(HttpStatusCode.BadRequest, adoptResponse.StatusCode);
        Assert.Equal(before, await File.ReadAllTextAsync(file));

        // Still external in the catalog.
        var afterList = await client.GetAsync("/api/skills?origin=external");
        var after = await afterList.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Contains(after.GetProperty("items").EnumerateArray(),
            i => i.GetProperty("name").GetString() == "adopt-broken");
    }

    [Fact]
    public async Task PostAdopt_UnknownId_Returns404()
    {
        var client = EnsureClient();
        var unknown = Ulid.NewUlid().ToString();

        var adoptResponse = await client.PostAsync($"/api/skills/{unknown}/adopt", null);
        Assert.Equal(HttpStatusCode.NotFound, adoptResponse.StatusCode);
    }

    [Fact]
    public async Task PostAdopt_ElingSkill_Returns409()
    {
        var client = EnsureClient();
        var created = await PostSkillAsync(client, new
        {
            name = "adopt-eling",
            description = "already managed",
            body = "# adopt-eling\n\nE."
        });
        var id = created.GetProperty("id").GetString()!;

        var adoptResponse = await client.PostAsync($"/api/skills/{id}/adopt", null);
        Assert.Equal(HttpStatusCode.Conflict, adoptResponse.StatusCode);
        var failure = await adoptResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("skill_conflict", failure.GetProperty("code").GetString());
        Assert.Contains("already Eling-managed", failure.GetProperty("message").GetString());
    }

    [Fact]
    public async Task PostAdopt_TrashedExternalSkill_Returns400()
    {
        var client = EnsureClient();
        await SeedAdoptableForeignSkillAsync("adopt-trashed");
        var rescan = await client.PostAsync("/api/skills/rescan", null);
        Assert.Equal(HttpStatusCode.OK, rescan.StatusCode);

        var listResponse = await client.GetAsync("/api/skills?origin=external");
        var list = await listResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var externalItem = list.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("name").GetString() == "adopt-trashed");
        var id = externalItem.GetProperty("id").GetString()!;

        var deleteResponse = await client.DeleteAsync($"/api/skills/{id}");
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);
        var trashFile = Path.Combine(CatalogRoot, ".trash", "skills", "adopt-trashed", "SKILL.md");
        var before = await File.ReadAllTextAsync(trashFile);

        var adoptResponse = await client.PostAsync($"/api/skills/{id}/adopt", null);
        Assert.Equal(HttpStatusCode.BadRequest, adoptResponse.StatusCode);
        Assert.Equal(before, await File.ReadAllTextAsync(trashFile));
    }

    /// <summary>
    /// Drops a foreign folder whose frontmatter IS adoptable (valid YAML, a
    /// name matching the folder, a description) — the shape skill_adopt accepts.
    /// </summary>
    private static async Task SeedAdoptableForeignSkillAsync(string name)
    {
        var folder = Path.Combine(SkillsDirectory, name);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(
            Path.Combine(folder, "SKILL.md"),
            $"---\nname: {name}\ndescription: kept description\ntags:\n  - seeded\n---\n# {name}\n\nverbatim body\n");
    }

    /// <summary>
    /// Drops a foreign (non-Eling, no frontmatter) SKILL.md folder into the
    /// isolated catalog — the exact shape the scanner indexes as external.
    /// </summary>
    private static async Task SeedForeignSkillAsync(string name)
    {
        var folder = Path.Combine(SkillsDirectory, name);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(
            Path.Combine(folder, "SKILL.md"),
            $"# {name}\n\nExternally supplied skill seeded by a test; Eling must treat it as read-only.\n");
    }
}
