using Eling.Backend;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Agent.Services;
using Eling.Backend.Apiker;
using Eling.Backend.Bootstrap;
using Eling.Backend.Codebase;
using Eling.Backend.FileSystem;
using Eling.Backend.Judging;
using Eling.Backend.Mcp.Filters;
using Eling.Backend.Mcp.Telemetry;
using Eling.Backend.Scope;
using Eling.Backend.Shell;
using Eling.Backend.Tools;
using Eling.Backend.Updates;
using Eling.Core;
using Eling.Core.Audit;
using Eling.Core.Audit.Storage;
using Eling.Core.Apiker;
using Eling.Core.Codebase;
using Eling.Core.FileSystem;
using Eling.Core.Memory;
using Eling.Core.Memory.Serialization;
using Eling.Core.Memory.Storage;
using Eling.Core.Recall;
using Eling.Core.Scope;
using Eling.Core.Skill;
using Eling.Core.Skill.Scanning;
using Eling.Core.Skill.Storage;
using Eling.Core.Skill.Store;
using Eling.Core.Docs;
using Eling.Core.Docs.Storage;
using Eling.Core.Projects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp;

public static class McpServiceExtensions
{
    public static IServiceCollection AddElingCoreServices(this IServiceCollection services, string rootPath = ".eling")
    {
        // rootPath is the data directory (e.g. ".eling" or "/projects/a/.eling")
        var normalizedDataDir = Path.GetFullPath(rootPath);
        var projectRoot = normalizedDataDir.EndsWith(ProjectScope.DataDirectoryName, StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(normalizedDataDir) ?? normalizedDataDir
            : normalizedDataDir;
        var projectScope = new ProjectScope(projectRoot);
        // Ensure the requested data directory is the one we use (support temp/test dirs)
        var dataDirectory = normalizedDataDir;
        var userScope = UserScope.Resolve(Environment.GetEnvironmentVariable("ELING_USER_SCOPE"));

        // Project-scoped storage (primary, backward compatible)
        services.AddSingleton<IMemoryStorage>(new FileSystemMemoryStorage(dataDirectory));
        services.AddSingleton<IMemoryIndex>(sp => CreateMemoryIndex(dataDirectory, sp.GetService<ILoggerFactory>()));
        services.AddSingleton<IIntentionStorage>(new FileSystemIntentionStorage(dataDirectory));
        services.AddScoped<IMemoryService, MemoryService>();

        // Global storage under UserScope (real global scope, no project runtime required)
        services.AddKeyedSingleton<IMemoryStorage>("global", (sp, key) => new FileSystemMemoryStorage(userScope.GlobalDataDirectory));
        services.AddKeyedSingleton<IMemoryIndex>("global", (sp, key) => CreateMemoryIndex(userScope.GlobalDataDirectory, sp.GetService<ILoggerFactory>()));

        // Skill subsystem: machine-global catalog, dedicated index.
        AddSkillServices(services);

        // Docs subsystem: document catalog with FTS5, scope policy, offer policy.
        var chain = new ScopeChain(projectScope.Root, [projectScope]);
        AddDocsServices(services, chain);

        // Scope policy & merger — application layer owns scope decisions
        services.AddSingleton<IMemoryScopePolicy, MemoryScopePolicy>();
        services.AddSingleton<IMemoryMerger, MemoryMerger>();
        services.TryAddSingleton<IMemoryChangeNotifier>(NullMemoryChangeNotifier.Instance);

        // The audit trail (design §6.1) is registered per host by
        // AddElingAuditTrail, not here — see the note on that method.

        // Project-local storage under the central shard (machine-local,
        // worktree-shared via the canonical root). Lazy: nothing touches
        // disk until an actual read/write.
        var localCanonicalRoot = CanonicalProjectRoot.Resolve(projectScope.Root);
        var localDir = ElingPaths.ResolveProjectLocalDir(localCanonicalRoot);
        services.AddKeyedSingleton<IMemoryStorage>("project-local", (sp, key) => new FileSystemMemoryStorage(localDir));
        services.AddKeyedSingleton<IMemoryIndex>("project-local", (sp, key) => CreateMemoryIndex(localDir, sp.GetService<ILoggerFactory>()));

        // Scoped service: Project + Global + ProjectLocal, with Project priority on merge
        services.AddScoped<IScopedMemoryService>(sp =>
        {
            var policy = sp.GetRequiredService<IMemoryScopePolicy>();
            var merger = sp.GetRequiredService<IMemoryMerger>();
            var projectService = sp.GetRequiredService<IMemoryService>();
            var globalStorage = sp.GetRequiredKeyedService<IMemoryStorage>("global");
            var globalIndex = sp.GetRequiredKeyedService<IMemoryIndex>("global");
            var globalService = new MemoryService(globalStorage, globalIndex);
            var localStorage = sp.GetRequiredKeyedService<IMemoryStorage>("project-local");
            var localIndex = sp.GetRequiredKeyedService<IMemoryIndex>("project-local");
            var localService = new MemoryService(localStorage, localIndex);
            return new ScopedMemoryService(projectService, globalService, policy, merger, projectScope.Root, localService, localCanonicalRoot, auditLogger: sp.GetService<IAuditLogger>(), logger: sp.GetService<ILogger<ScopedMemoryService>>());
        });

        // Bounded filesystem tools sandboxed to the project root.
        services.TryAddSingleton<IFileSystemService>(new FileSystemService(projectScope.Root));
        services.TryAddSingleton(new ShellSessionRoot(projectScope.Root));

        AddCodebaseServices(services, projectScope.Root);

        services.AddScoped<IRecallService, RecallService>();
        services.AddScoped<IMemoryMaintenanceService, MemoryMaintenanceService>();

        services.TryAddSingleton<IProjectScopePolicyStore>(sp =>
            new JsonProjectScopePolicyStore(userScope, logger: sp.GetService<ILogger<JsonProjectScopePolicyStore>>()));

        services.AddSingleton(sp => new ToolPolicyStore(
            userScope,
            sp.GetService<ILoggerFactory>()?.CreateLogger<ToolPolicyStore>()
                ?? NullLogger<ToolPolicyStore>.Instance));

        AddShellConfigStore(services, userScope);
        AddApikerServices(services, userScope);
        AddShellJobs(services, userScope);

        return services;
    }

    public static IServiceCollection AddElingCoreServices(this IServiceCollection services, ProjectScope projectScope, UserScope userScope)
        => services.AddElingCoreServices(new ScopeChain(projectScope.Root, [projectScope]), userScope);

    /// <summary>
    /// Registers the memory graph from an ordered scope chain: one storage pair
    /// per chain level plus the global store. The head level is the write
    /// target; an uninitialized (empty) chain registers no project levels, so
    /// project writes fail with <see cref="ProjectScopeNotInitializedException"/>
    /// until the user approves <c>memory_init_project</c>. Storage instances are
    /// lazy — nothing touches disk until an actual read/write.
    /// </summary>
    public static IServiceCollection AddElingCoreServices(this IServiceCollection services, ScopeChain chain, UserScope userScope)
    {
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(userScope);

        // Global storage under UserScope (real global scope, no project runtime required)
        services.AddKeyedSingleton<IMemoryStorage>("global", (sp, key) => new FileSystemMemoryStorage(userScope.GlobalDataDirectory));
        services.AddKeyedSingleton<IMemoryIndex>("global", (sp, key) => CreateMemoryIndex(userScope.GlobalDataDirectory, sp.GetService<ILoggerFactory>()));

        // Skill subsystem: machine-global catalog, dedicated index.
        AddSkillServices(services);

        // Docs subsystem: document catalog with FTS5, scope policy, offer policy.
        AddDocsServices(services, chain);

        // Scope policy & merger — application layer owns scope decisions
        services.AddSingleton<IMemoryScopePolicy, MemoryScopePolicy>();
        services.AddSingleton<IMemoryMerger, MemoryMerger>();
        services.TryAddSingleton<IMemoryChangeNotifier>(NullMemoryChangeNotifier.Instance);

        // Back-compat non-scoped surface: head level storage when initialized,
        // otherwise an uninitialized path value (never created on disk).
        var headDataDirectory = chain.Head?.DataDirectory
            ?? Path.Combine(chain.Cwd, ProjectScope.DataDirectoryName);
        services.AddSingleton<IMemoryStorage>(new FileSystemMemoryStorage(headDataDirectory));
        services.AddSingleton<IMemoryIndex>(sp => CreateMemoryIndex(headDataDirectory, sp.GetService<ILoggerFactory>()));
        services.AddSingleton<IIntentionStorage>(new FileSystemIntentionStorage(headDataDirectory));
        services.AddScoped<IMemoryService, MemoryService>();

        // The audit trail is a host concern (AddElingAuditTrail): it resolves the
        // machine-global store, which a core-graph-only harness must not touch.

        // Semantic judge: per-user settings that name a saved AI provider and a model. The
        // provider list is the same file the dashboard and desktop use, so the MCP host reads
        // what the user saved. Unconfigured judges fail cheaply and MemoryService falls back.
        services.TryAddSingleton(sp => new ProviderStore(
            CentralAgentDirectory.Resolve(),
            sp.GetService<ILoggerFactory>()?.CreateLogger<ProviderStore>()
                ?? NullLogger<ProviderStore>.Instance));
        services.TryAddSingleton(new ClaudeCodeLocator(
            () => Environment.GetEnvironmentVariable("PATH"),
            () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        services.TryAddSingleton(sp => new ClaudeCodeJudgeCall(
            sp.GetRequiredService<ClaudeCodeLocator>(),
            sp.GetService<ILoggerFactory>()?.CreateLogger<ClaudeCodeJudgeCall>()
                ?? NullLogger<ClaudeCodeJudgeCall>.Instance));
        services.AddSingleton(sp => new SemanticJudgeStore(
            userScope,
            sp.GetRequiredService<ProviderStore>(),
            sp.GetService<ILoggerFactory>()?.CreateLogger<SemanticJudgeStore>()
                ?? NullLogger<SemanticJudgeStore>.Instance));
        services.TryAddSingleton(sp => new ProviderSemanticJudge(
            sp.GetRequiredService<SemanticJudgeStore>(),
            sp.GetService<ILoggerFactory>()?.CreateLogger<ProviderSemanticJudge>()
                ?? NullLogger<ProviderSemanticJudge>.Instance,
            options: null,
            claude: sp.GetRequiredService<ClaudeCodeJudgeCall>()));
        services.TryAddSingleton<ISemanticJudge>(sp => sp.GetRequiredService<ProviderSemanticJudge>());

        // The recall-overflow summarizer is the same judge; it never starts Claude Code.
        services.TryAddSingleton<ISemanticSummarizer>(sp => sp.GetRequiredService<ProviderSemanticJudge>());

        // Logging falls back to a null logger so the judge stays constructible in tests
        // and in hosts with no logging configured; a real host always supplies one.
        ILogger<MemoryService> MemoryLogger(IServiceProvider sp) =>
            sp.GetService<ILoggerFactory>()?.CreateLogger<MemoryService>()
            ?? NullLogger<MemoryService>.Instance;

        // Project-local storage under the central shard (machine-local,
        // worktree-shared via the canonical root). Lazy: nothing touches
        // disk until an actual read/write.
        var localCanonicalRoot = CanonicalProjectRoot.Resolve(chain.Cwd);
        var localDir = ElingPaths.ResolveProjectLocalDir(localCanonicalRoot);
        services.AddKeyedSingleton<IMemoryStorage>("project-local", (sp, key) => new FileSystemMemoryStorage(localDir));
        services.AddKeyedSingleton<IMemoryIndex>("project-local", (sp, key) => CreateMemoryIndex(localDir, sp.GetService<ILoggerFactory>()));

        // Scoped service: chain levels + Global + ProjectLocal, with level-grouped merge
        services.AddScoped<IScopedMemoryService>(sp =>
        {
            var policy = sp.GetRequiredService<IMemoryScopePolicy>();
            var merger = sp.GetRequiredService<IMemoryMerger>();
            var judge = sp.GetService<ISemanticJudge>();
            var logger = MemoryLogger(sp);
            var globalStorage = sp.GetRequiredKeyedService<IMemoryStorage>("global");
            var globalIndex = sp.GetRequiredKeyedService<IMemoryIndex>("global");
            var globalService = new MemoryService(globalStorage, globalIndex, new SmartSaveOptions(), judge, logger);
            var levels = new List<ProjectLevel>();
            foreach (var level in chain.Levels)
            {
                var service = new MemoryService(
                    new FileSystemMemoryStorage(level.DataDirectory),
                    CreateMemoryIndex(level.DataDirectory, sp.GetService<ILoggerFactory>()),
                    new SmartSaveOptions(),
                    judge,
                    logger);
                levels.Add(new ProjectLevel(level, service));
            }
            var localStorage = sp.GetRequiredKeyedService<IMemoryStorage>("project-local");
            var localIndex = sp.GetRequiredKeyedService<IMemoryIndex>("project-local");
            var localService = new MemoryService(localStorage, localIndex, new SmartSaveOptions(), judge, logger);
            return new ScopedMemoryService(levels, globalService, policy, merger, chain.Cwd, localService: localService, canonicalRoot: localCanonicalRoot, auditLogger: sp.GetService<IAuditLogger>(), logger: sp.GetService<ILogger<ScopedMemoryService>>());
        });

        services.AddScoped<IRecallService, RecallService>();
        services.AddScoped<IMemoryMaintenanceService, MemoryMaintenanceService>();

        // Same sandbox wiring for the scope-chain path: the filesystem belongs to
        // the memory head, while the shell operates on the launched workspace.
        services.TryAddSingleton<IFileSystemService>(
            new FileSystemService(chain.Head?.Root ?? chain.Cwd));
        services.TryAddSingleton(new ShellSessionRoot(chain.Cwd));

        // The codebase index is rooted at the working directory — the
        // workspace the backend was launched in — never at the nearest
        // .eling ancestor. Memory scope follows .eling; code follows where
        // the agent actually works.
        AddCodebaseServices(services, chain.Cwd);

        services.TryAddSingleton<IProjectScopePolicyStore>(sp =>
            new JsonProjectScopePolicyStore(userScope, logger: sp.GetService<ILogger<JsonProjectScopePolicyStore>>()));

        services.AddSingleton(sp => new ToolPolicyStore(
            userScope,
            sp.GetService<ILoggerFactory>()?.CreateLogger<ToolPolicyStore>()
                ?? NullLogger<ToolPolicyStore>.Instance));

        AddShellConfigStore(services, userScope);
        AddApikerServices(services, userScope);
        AddShellJobs(services, userScope);

        // Update-check graph (cache readers only — no background pump here, so MCP
        // peers never fetch; the dashboard owner writes the shared cache file).
        UpdateServices.Add(services, userScope);

        return services;
    }

    /// <summary>
    /// Registers the machine-global skill subsystem in one place for both
    /// overloads: a dedicated SQLite index (separate from the memories/snippets
    /// index), file storage over the universal catalog (<c>~/.agents/skills</c>),
    /// the application service, the catalog scanner, and the startup hosted
    /// service that fires the scan without blocking boot. Tools cover both
    /// origins on reads and stay read-only for external skills on writes.
    /// </summary>
    private static void AddSkillServices(IServiceCollection services)
    {
        services.AddSingleton<ISkillIndex>(_ => new SqliteSkillIndex(SkillCatalogPaths.IndexFilePath));
        services.AddSingleton<ISkillStorage>(sp => new FileSystemSkillStorage(
            SkillCatalogPaths.CatalogDirectory,
            sp.GetService<ILogger<FileSystemSkillStorage>>()));
        services.AddSingleton<ISkillService, SkillService>();
        // The skill store: a user-configured repository list, fetched on demand.
        services.AddSingleton<SkillStoreConfigStore>();
        services.AddSingleton<ISkillStoreService, SkillStoreService>();
        // Sources scanned besides the catalog: local agentic folders discovered
        // structurally, plus the cache of each configured store repository.
        services.AddSingleton<ISkillSourceProvider>(sp => new CompositeSkillSourceProvider(
            new LocalSkillSourceProvider(),
            new SkillStoreSourceProvider(sp.GetRequiredService<SkillStoreConfigStore>())));
        services.AddSingleton<ISkillCatalogScanner>(sp => new SkillCatalogScanner(
            sp.GetRequiredService<ISkillIndex>(),
            sp.GetRequiredService<ISkillSourceProvider>(),
            sp.GetService<ILogger<SkillCatalogScanner>>()));
        // Fire-and-forget reconciliation at host start; never blocks boot and
        // never takes the host down on a scan failure (see the service).
        services.AddHostedService<Eling.Backend.Bootstrap.SkillCatalogScanHostedService>();
    }

    /// <summary>
    /// Registers the docs subsystem: document catalog with dual FTS5 (porter + trigram),
    /// scope policy (coverage patterns + decision), offer policy, and audit trail.
    /// The index placement respects the scope decision (ask/disabled/clear).
    /// </summary>
    private static void AddDocsServices(IServiceCollection services, ScopeChain chain)
    {
        var currentRoot = chain.Cwd;
        var canonicalRoot = CanonicalProjectRoot.Resolve(currentRoot);
        var dataDir = ElingPaths.ResolveDataDir();
        var auditPath = Path.Combine(dataDir, "docs-audit.db");

        // One-time cutover: lift audit rows out of the old per-workspace index
        // BEFORE the new index can rebuild (and archive) it.
        var legacyIndexPath = Path.Combine(canonicalRoot, ElingPaths.DotElingDirName, "docs-index.db");
        if (File.Exists(legacyIndexPath))
        {
            DocsMigration.ExportLegacyStateAsync(
                legacyIndexPath,
                new SqliteDocsAuditStore(auditPath)).GetAwaiter().GetResult();
        }

        // The global SQLite database is the docs store; audit has its own file.
        // Disposable index: it lives with the other rebuildable databases and a
        // rescan repopulates it, so the old <data>/docs.db is simply left behind.
        services.TryAddSingleton<IDocsIndex>(_ =>
        {
            var indexesDir = ElingPaths.ResolveIndexesDir();
            Directory.CreateDirectory(indexesDir);
            return new SqliteDocsIndex(Path.Combine(indexesDir, "docs.db"));
        });
        services.TryAddSingleton<IDocsAuditStore>(_ => new SqliteDocsAuditStore(auditPath));

        services.AddSingleton<DocsService>(sp =>
        {
            var roots = sp.GetService<IWorkspacesRegistry>()?.ListAsync().GetAwaiter().GetResult()
                           .Where(w => Directory.Exists(w.WorkspaceRoot))
                           .Select(w => w.WorkspaceRoot)
                           .ToList() ?? [];
            if (!roots.Any(r => string.Equals(r, currentRoot, StringComparison.OrdinalIgnoreCase)))
                roots.Insert(0, currentRoot);
            return new DocsService(
                sp.GetRequiredService<IDocsIndex>(),
                sp.GetRequiredService<IDocsAuditStore>(),
                roots,
                sp.GetService<ILogger<DocsService>>());
        });

        // Watcher for on-disk changes — started only by the dashboard owner.
        services.TryAddSingleton(sp => new DocsDirWatcher(
            sp.GetRequiredService<DocsService>(),
            sp.GetRequiredService<MemoryChangeBroadcaster>(),
            sp.GetService<IWorkspacesRegistry>(),
            sp.GetService<ILogger<DocsDirWatcher>>()));
    }

    private static void AddApikerServices(IServiceCollection services, UserScope userScope)
    {
        services.TryAddSingleton(sp => new JsonApikerStore(
            userScope,
            sp.GetService<ILoggerFactory>()?.CreateLogger<JsonApikerStore>()
                ?? NullLogger<JsonApikerStore>.Instance));
        services.TryAddSingleton(sp => new ApikerConfigStore(
            userScope,
            sp.GetService<ILoggerFactory>()?.CreateLogger<ApikerConfigStore>()
                ?? NullLogger<ApikerConfigStore>.Instance));
        services.TryAddSingleton(sp => new ApikerTreeStateStore(
            userScope,
            sp.GetService<ILoggerFactory>()?.CreateLogger<ApikerTreeStateStore>()
                ?? NullLogger<ApikerTreeStateStore>.Instance));
        services.TryAddSingleton(sp => new ApikerHttpExecutor(
            sp.GetService<ILoggerFactory>()?.CreateLogger<ApikerHttpExecutor>()));
    }

    private static void AddShellConfigStore(IServiceCollection services, UserScope userScope)
        => services.AddSingleton(sp => new ShellConfigStore(
            userScope,
            sp.GetService<ILoggerFactory>()?.CreateLogger<ShellConfigStore>()
                ?? NullLogger<ShellConfigStore>.Instance));

    /// <summary>
    /// Background-job services are registered in both host paths so the
    /// dashboard host can resolve the same file-backed registry as every MCP
    /// stdio host. No in-memory list is authoritative.
    /// </summary>
    private static void AddShellJobs(IServiceCollection services, UserScope userScope)
    {
        services.AddSingleton(sp => new ShellProcessProbe(
            sp.GetService<ILoggerFactory>()?.CreateLogger<ShellProcessProbe>()
                ?? NullLogger<ShellProcessProbe>.Instance));

        services.AddSingleton(sp => new ShellJobStore(
            userScope,
            sp.GetRequiredService<ShellProcessProbe>(),
            sp.GetService<ILoggerFactory>()?.CreateLogger<ShellJobStore>()
                ?? NullLogger<ShellJobStore>.Instance));

        services.AddSingleton(sp => new ShellGuard(
            sp.GetRequiredService<ShellConfigStore>(),
            sp.GetRequiredService<ShellSessionRoot>(),
            sp.GetService<ILoggerFactory>()?.CreateLogger<ShellGuard>()));

        services.AddSingleton(sp => new ShellJobLauncher(
            sp.GetRequiredService<ShellJobStore>(),
            sp.GetService<ILoggerFactory>()?.CreateLogger<ShellJobLauncher>()));
    }

    /// <summary>
    /// Registers the audit trail's writer for one host container: the JSONL file
    /// store plus its rebuildable SQLite cache over the single machine-global
    /// audit directory (design §6.1), batched by <see cref="BufferedAuditLogger"/>.
    /// </summary>
    /// <remarks>
    /// Host-level rather than part of <c>AddElingCoreServices</c> on purpose: the
    /// store root resolves through <see cref="CentralAuditDirectory"/> and
    /// <c>ElingPaths</c>, which honours <c>ELING_DATA_DIR</c> for the hosts that
    /// set it (amendment A2) but falls back to the real machine-global store when
    /// nothing does. A unit-test harness that builds only the core graph — the
    /// scope-chain DI tests, the agent-tool tests, the MCP tool tests — runs with
    /// that variable unset, and resolving the trail there would write test noise
    /// into the real store: the exact failure class amendment A2 was written
    /// about. Hosts therefore opt in explicitly: the MCP stdio host
    /// (<c>McpHostBuilder</c>) and the dashboard owner's HTTP host
    /// (<c>HttpLoop.BuildWebApplication</c>). Both write one trail; each
    /// container owns its own writer, which the store's process-wide write gate
    /// serializes (design §7.2).
    /// </remarks>
    public static IServiceCollection AddElingAuditTrail(this IServiceCollection services)
    {
        // One writer, one index, one container. The read API's endpoints
        // resolve the SAME cache the writer batches into, so a query sees what
        // the writer wrote — and the index is registered unconditionally: an
        // unregistered IAuditIndex parameter makes minimal-API route mapping
        // infer it as a request body (GET cannot have one) and fail the host
        // at startup, which is exactly how 62 host-based tests failed before
        // this registration existed.
        services.TryAddSingleton(sp => CreateAuditWriter(sp));
        services.TryAddSingleton<IAuditLogger>(sp =>
        {
            var writer = sp.GetRequiredService<AuditTrailWriter>();
            return new DisposableAuditLogger(
                new BufferedAuditLogger(
                    writer.Store,
                    writer.Index,
                    new AuditOptions(),
                    TimeProvider.System,
                    sp.GetService<ILogger<BufferedAuditLogger>>()),
                sp.GetService<ILogger<DisposableAuditLogger>>());
        });
        services.TryAddSingleton<IAuditIndex>(sp =>
            sp.GetRequiredService<AuditTrailWriter>().Index ?? throw new InvalidOperationException(
                "The audit index failed to initialize; the audit read API has no cache to answer from."));
        // The store watcher behind the per-trail live topics ("audit:changes" /
        // "audit:access"). Registered on every opted-in host but started by the
        // dashboard owner only (see DashboardRoutes): peers own no SSE
        // subscribers, and an unstarted watcher holds no file handles. The
        // factory resolves lazily, so registration order against the
        // broadcaster does not matter.
        services.TryAddSingleton(sp => new AuditDirWatcher(
            CentralAuditDirectory.Resolve(),
            sp.GetRequiredService<MemoryChangeBroadcaster>(),
            sp.GetService<ILogger<AuditDirWatcher>>()));
        return services;
    }

    /// <summary>
    /// One container's audit trail: the file store and its rebuildable cache,
    /// shared by the writer (above) and the read API. A nested record so no
    /// file-scoped helper type is needed and no tuple appears.
    /// </summary>
    private sealed record AuditTrailWriter(
        AuditFileStore Store,
        IAuditIndex? Index);

    public static IServiceCollection AddElingMcpServerStdio(this IServiceCollection services)
    {
        services.AddMcpServer(options =>
        {
            options.ServerInstructions = ServerInstructions.Default;
        })
        .WithStdioServerTransport()
        .WithElingTools()
        .WithRequestFilters(filters =>
        {
            // Telemetry stays outermost so blocked calls are still logged
            // for audit; the policy filter rejects disabled tools before
            // the tool handler runs.
            filters.AddCallToolFilter(ToolTelemetryFilter.Create());
            // The ambient audit actor: every entry recorded underneath a tool
            // call carries the calling client (design §5, amendment A3). It sits
            // inside telemetry — which stays outermost — and outside the policy
            // filter, so a rejected call still carries the actor it was made as.
            filters.AddCallToolFilter(AuditActorFilter.Create());
            filters.AddCallToolFilter(ToolPolicyFilters.CreateCallFilter());
            // Catches any unhandled exception from the tool handler or inner filters
            // and translates it into CallToolResult with IsError = true, so outer filters
            // (telemetry, audit actor) still record the completed call and duration.
            filters.AddCallToolFilter(ToolExceptionFilter.Create());
            // Advisory only: after a stretch of productive calls with no
            // memory_save yet this session, appends a short harvest reminder
            // to the result. Never blocks or rewrites anything.
            filters.AddCallToolFilter(HarvestNudgeFilter.Create());
            filters.AddListToolsFilter(ToolPolicyFilters.CreateListFilter());
            // The first tools/list after the initialize handshake is the
            // in-process MCP-ready milestone for the startup stopwatch.
            filters.AddListToolsFilter(StartupTimingFilter.Create());
        });

        return services;
    }

    /// <summary>
    /// Registers the codebase services for one workspace root: the index
    /// (global store, per-workspace DB file), the watcher singleton, and the
    /// dashboard's multi-project rebuild job with its progress channel.
    /// The watcher loop itself starts only on the dashboard owner.
    /// Single home for both <c>AddElingCoreServices</c> overloads.
    /// </summary>
    private static void AddCodebaseServices(IServiceCollection services, string projectRoot)
    {
        services.TryAddSingleton(sp => new CodebaseIndexService(
            projectRoot,
            new SqliteCodebaseIndex(
                Eling.Core.Scope.ElingPaths.ResolveCodebaseDbPath(projectRoot),
                logger: sp.GetService<ILogger<SqliteCodebaseIndex>>()),
            sp.GetService<ILogger<CodebaseIndexService>>()));
        services.TryAddSingleton<CodebaseWatcherService>();
        services.TryAddSingleton<CodebaseRebuildBroadcaster>();
        services.TryAddSingleton<CodebaseRebuildJobRunner>();
    }

    /// <summary>
    /// Creates the audit trail's single writer over the machine-global store
    /// (design §6.1): the JSONL file store plus its rebuildable SQLite cache,
    /// batched by <see cref="BufferedAuditLogger"/>. The store root resolves
    /// through <see cref="CentralAuditDirectory"/>, so the <c>ELING_DATA_DIR</c>
    /// override isolates a test scope exactly as it does for logs (amendment A2).
    /// </summary>
    /// <remarks>
    /// The host's container owns the singleton's lifetime and disposes it at
    /// shutdown, which drains the flusher channel — both hosts dispose their
    /// provider (the MCP host on host disposal, the dashboard owner per HTTP
    /// host attempt in <see cref="HttpLoop"/>), so the change trail's pending
    /// entries always land. The logger is wrapped in
    /// <see cref="DisposableAuditLogger"/> because the engine drains only
    /// asynchronously, and a container disposed synchronously would otherwise
    /// refuse the singleton.
    /// </remarks>
    private static AuditTrailWriter CreateAuditWriter(IServiceProvider sp)
    {
        var auditRoot = CentralAuditDirectory.Resolve();
        var store = new AuditFileStore(auditRoot, TimeProvider.System);
        var index = new SqliteAuditIndex(ElingPaths.ResolveIndexesDir(), store, sp.GetService<ILogger<SqliteAuditIndex>>());

        // The index is a cache that starts empty and creates its tables only on
        // initialize. Left uninitialized, the logger's first flush would fail on
        // a missing table — swallowed fail-open, but the batch's per-entry
        // confirmations are set after the index write, so every change entry
        // would wait out its whole FlushTimeout instead of returning confirmed
        // (amendment A6). Initializing here, before the logger exists, is what
        // keeps the change trail durable-before-return.
        var indexed = TryInitializeIndex(index);
        return new AuditTrailWriter(store, indexed ? index : null);
    }

    private static bool TryInitializeIndex(SqliteAuditIndex index)
    {
        try
        {
            index.InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
            return true;
        }
        catch
        {
            // A cache that cannot be created is not worth failing the host over:
            // the JSONL stays canonical (design §6.3) and a rebuild repopulates
            // the index later. Returning false keeps the logger on the JSONL
            // alone rather than on an index whose first insert would fail and
            // hold every change entry's confirmation for the full FlushTimeout.
            return false;
        }
    }

    /// <summary>
    /// Creates the memory FTS index for a data directory, migrating a legacy
    /// <c>index.db</c> (pre-rename) on first use so existing installs keep
    /// their memory search index. Migration failures (locked -wal, permissions)
    /// fall back to a fresh <c>memory.db</c> so boot never blocks.
    /// </summary>
    private static IMemoryIndex CreateMemoryIndex(string dataDirectory, ILoggerFactory? loggerFactory = null)
    {
        MigrateLegacyIndexDb(dataDirectory, loggerFactory);
        return new SqliteMemoryIndex(Path.Combine(dataDirectory, "memory.db"));
    }

    private static void MigrateLegacyIndexDb(string dataDirectory, ILoggerFactory? loggerFactory)
    {
        var memory = Path.Combine(dataDirectory, "memory.db");
        var legacy = Path.Combine(dataDirectory, "index.db");
        if (File.Exists(memory) || !File.Exists(legacy))
        {
            return;
        }

        var logger = (loggerFactory ?? NullLoggerFactory.Instance)
            .CreateLogger(nameof(MigrateLegacyIndexDb));
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var source = legacy + suffix;
            if (!File.Exists(source))
            {
                continue;
            }

            try
            {
                File.Move(source, memory + suffix, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The install still works — memory.db is created fresh and the
                // index is rebuilt on first use — but the user has to be told,
                // because their existing memories stop being searchable until
                // then, which looks exactly like data loss and is not.
                logger.LogWarning(
                    ex,
                    "Could not migrate legacy memory index '{Source}' to '{Target}'. Memories are intact, "
                    + "but the search index starts empty and is rebuilt on first use.",
                    source,
                    memory + suffix);
            }
        }
    }
}