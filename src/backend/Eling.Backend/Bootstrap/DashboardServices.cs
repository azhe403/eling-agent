using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Eling.Backend.Agent.Infrastructure.Ai;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Apiker;
using Eling.Backend.Approval;
using Eling.Backend.Backup;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Claude;
using Eling.Backend.Agent.Services.Tools;
using Eling.Backend.Converters;
using Eling.Backend.Database;
using Eling.Backend.Identity;
using Eling.Backend.Mcp;
using Eling.Backend.Notifications;
using Eling.Backend.Services;
using Eling.Backend.Shell;
using Eling.Backend.Updates;
using Eling.Core;
using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Codebase;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using Eling.Core.Database.SqlFiles;
using Eling.Core.Database.Writes;
using Eling.Core.CommitLease;
using Eling.Core.Memory;
using Eling.Core.Notifications;
using Eling.Core.Projects;
using Eling.Core.Scope;
using Eling.Core.Skill;
using Eling.Core.Skill.Scanning;
using Eling.Core.Skill.Store;
using Eling.Core.Workspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Bootstrap;

public static class DashboardServices
{
    public static void Register(
        IServiceCollection services,
        ProjectContext context,
        AppServices? shared = null,
        bool isOwnerMode = true,
        int? coordinatorPort = null)
    {
        // The host's first sink must already write the stored log format
        // (text/jsonl): reading the user-scope setting here, before any logger
        // is live, keeps every restart consistent with the last saved value.
        var initialLogFormat = new Eling.Backend.Logging.LogConfigStore(
                context.UserScope,
                NullLogger<Eling.Backend.Logging.LogConfigStore>.Instance)
            .GetFormat();
        services.AddElingLogging(
            projectId: ProjectId.FromWorkspace(context.Chain.Cwd, context.IsUserHome),
            initialFormat: initialLogFormat);
        services.AddElingCoreServices(context.Chain, context.UserScope);

        services.TryAddSingleton(sp =>
        {
            var root = context.Chain.Cwd;
            var dbPath = Eling.Core.Scope.ElingPaths.ResolveCodebaseDbPath(root);
            return new CodebaseIndexService(root, new SqliteCodebaseIndex(dbPath));
        });

        services.TryAddSingleton<Eling.Core.Codebase.CodebaseFileReader>();

        // The controller and the lease snapshot factory resolve the project
        // context from DI; the MCP host registers it the same way.
        services.TryAddSingleton(context);

        services.TryAddSingleton<Services.ProjectScopeCatalog>();
        services.TryAddSingleton<Services.ProcessMetricsTracker>();

        // The workspace tree's open/closed shape belongs to the user, not to one
        // process: both the desktop app and the dashboard read and write it here.
        services.TryAddSingleton(sp => new Eling.Core.Workspaces.WorkspaceExpansionStore(
            Path.Combine(context.UserScope.ConfigDirectory, "workspace-expansion.json"),
            sp.GetService<ILogger<WorkspaceExpansionStore>>()));

        // Per-user log format (text/jsonl) lives in <user-scope>/config/log.json,
        // shared with every MCP host. The dashboard owner mutates it through the
        // /api/logs/config endpoint; the switcher applies the change live.
        services.TryAddSingleton(sp => new Eling.Backend.Logging.LogConfigStore(
            context.UserScope,
            sp.GetService<ILogger<Eling.Backend.Logging.LogConfigStore>>()
                ?? NullLogger<Eling.Backend.Logging.LogConfigStore>.Instance));

        if (shared != null)
        {
            services.AddSingleton(shared.Registry);
            services.AddSingleton(shared.Broadcaster);
            services.AddSingleton<IMemoryChangeNotifier>(_ => shared.Broadcaster);
            // One store instance for this process: the shared broadcaster already
            // publishes activity into it, and the owner's file watcher covers the
            // SSE wake-up for entries this process writes.
            services.AddSingleton(shared.NotificationStore);
        }
        else
        {
            services.AddSingleton<RuntimeRegistry>();
            services.AddSingleton<MemoryChangeBroadcaster>();
            services.AddSingleton<IMemoryChangeNotifier>(sp => sp.GetRequiredService<MemoryChangeBroadcaster>());
        }

        // Data backup: settings (with the secret token) and the service that
        // exports Apiker + global memories into the git mirror and restores
        // from it. The mirror is a small working copy under the config root,
        // never part of the backup itself.
        services.TryAddSingleton(sp => new DataBackupSettingsStore(
            context.UserScope,
            sp.GetService<ILogger<DataBackupSettingsStore>>() ?? NullLogger<DataBackupSettingsStore>.Instance));
        services.TryAddSingleton(sp => new DataBackupService(
            context.UserScope,
            sp.GetRequiredService<JsonApikerStore>(),
            sp.GetRequiredService<RuntimeRegistry>(),
            sp.GetRequiredService<DataBackupSettingsStore>(),
            sp.GetService<ILogger<DataBackupService>>() ?? NullLogger<DataBackupService>.Instance));

        // eling-mediated skill mutations must reach the owner's SSE stream no
        // matter which container serves them; the owner has an in-proc path.
        // Peers tolerate this registration (non-owner HTTP hosts map no
        // routes, so nothing resolves it there).
        services.AddSingleton<ISkillChangeNotifier>(sp =>
            new BroadcasterSkillChangeNotifier(sp.GetRequiredService<MemoryChangeBroadcaster>()));

        services.AddSingleton<IMemoryScopePolicy, MemoryScopePolicy>();
        services.AddSingleton<IMemoryMerger, MemoryMerger>();
        services.AddScoped<IMemoryService>(sp =>
            sp.GetRequiredService<RuntimeRegistry>().ResolveMemoryService());

        var globalAgentDir = CentralAgentDirectory.Resolve();

        // The notification feed is one machine-shared JSON file, like the
        // commit-lease store. Every host can publish; only the dashboard owner
        // registers the SSE broadcaster (below), which the store picks up as
        // its change notifier when it resolves.
        services.TryAddSingleton(sp => new JsonNotificationStore(
            Path.Combine(globalAgentDir, "notifications.json"),
            TimeProvider.System,
            sp.GetService<ILogger<JsonNotificationStore>>(),
            sp.GetService<INotificationChangeNotifier>()));
        services.TryAddSingleton<INotificationStore>(sp => sp.GetRequiredService<JsonNotificationStore>());
        services.TryAddSingleton<INotificationPublisher>(sp => sp.GetRequiredService<JsonNotificationStore>());

        // Browser push subscriptions are machine-shared like the feed itself:
        // the dashboard owner sends the pushes, an MCP host only reads them.
        services.TryAddSingleton(sp => new JsonWebPushSubscriptionStore(
            Path.Combine(globalAgentDir, "web-push-subscriptions.json"),
            sp.GetService<ILogger<JsonWebPushSubscriptionStore>>()));
        services.TryAddSingleton<IWebPushSubscriptionStore>(sp =>
            sp.GetRequiredService<JsonWebPushSubscriptionStore>());

        var legacyProjectDir = context.EffectiveDataDir;
        var legacyConfigDir = context.UserScope.GlobalDataDirectory;
        var isTestIsolation = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ELING_AGENT_DATA_DIR"));

        if (shared is not null)
        {
            services.AddSingleton(shared.Workspaces);
            // The same lease store instance the MCP host registers; both hosts
            // in the single-binary process share it (mirrors Workspaces).
            services.AddSingleton(shared.CommitLeaseStore);
        }
        else
        {
            services.TryAddSingleton(sp => ActivatorUtilities.CreateInstance<Eling.Core.Projects.JsonWorkspaceRegistry>(
                sp,
                Path.Combine(globalAgentDir, "agent-workspaces.json")));
            // Standalone hosts (no shared AppServices) get their own store over
            // the same machine-global file, like JsonDatabaseConnectionStore.
            // Its change notifier is the in-proc broadcaster when one exists
            // (owner mode registers it below), so same-process mutations wake
            // the SSE stream without a loopback roundtrip; a peer relays to
            // us via the coordinator bridge instead.
            services.TryAddSingleton(sp => new JsonCommitLeaseStore(
                Path.Combine(globalAgentDir, "commit-leases.json"),
                sp.GetService<Services.CommitLeaseBroadcaster>(),
                timeProvider: TimeProvider.System,
                logger: sp.GetService<ILogger<JsonCommitLeaseStore>>(),
                notifications: sp.GetService<INotificationPublisher>()));
        }

        services.AddSingleton(sp => new ProviderStore(
            globalAgentDir,
            sp.GetRequiredService<ILogger<ProviderStore>>(),
            !isTestIsolation && File.Exists(Path.Combine(legacyProjectDir, "agent-provider.json"))
                ? legacyProjectDir
                : (!isTestIsolation ? legacyConfigDir : null)));

        services.AddSingleton<IDatabaseConnectionStore>(sp => new JsonDatabaseConnectionStore(
            Path.Combine(globalAgentDir, "databases.json"),
            sp.GetRequiredService<ILogger<JsonDatabaseConnectionStore>>()));

        // The shared approval queue, like the database registry above: one file
        // in the central Eling directory that every eling process on this
        // machine reads and writes. The gate is the waiting half the MCP tools
        // call; the dashboard host serves the queue's REST routes and resolves
        // both, so both are registered here (and in the MCP host).
        services.AddSingleton<IToolApprovalStore>(_ => new ToolApprovalStore(
            globalAgentDir,
            TimeProvider.System));
        services.AddSingleton<IToolApprovalGate>(sp => new ToolApprovalGate(
            sp.GetRequiredService<IToolApprovalStore>(),
            TimeProvider.System,
            notifications: sp.GetService<INotificationPublisher>(),
            logger: sp.GetService<ILogger<ToolApprovalGate>>()));

        services.AddSingleton<IDatabaseReadCache>(sp => new JsonDatabaseReadCache(
            globalAgentDir,
            sp.GetRequiredService<ILogger<JsonDatabaseReadCache>>()));
        services.TryAddSingleton<ISqlFileStore>(sp => new SqlFileStore(
            Path.Combine(globalAgentDir, "sql-files.json"),
            sp.GetService<ILogger<SqlFileStore>>()));

        services.AddSingleton<IDatabaseReadService>(sp => new DatabaseReadService(
            sp.GetRequiredService<IDatabaseReadCache>(),
            sp.GetRequiredService<ILogger<DatabaseReadService>>()));

        // The SQL write pipeline (db_insert/db_update/db_delete), on the same
        // approval queue as Redis; the dashboard host resolves it too because
        // it serves the MCP endpoint.
        services.TryAddSingleton<IAgentIdentity, GitAgentIdentity>();
        services.AddSingleton(sp => new DatabaseWriteService(
            sp.GetRequiredService<IDatabaseConnectionStore>(),
            sp.GetRequiredService<IDatabaseReadService>(),
            sp.GetRequiredService<IToolApprovalGate>(),
            sp.GetRequiredService<IAuditLogger>(),
            TimeProvider.System));

        services.AddSingleton<IRedisConnectionPool>(sp =>
            new RedisConnectionPool(logger: sp.GetService<ILogger<RedisConnectionPool>>()));
        services.AddSingleton<IRedisReadCache>(sp => new JsonRedisReadCache(
            globalAgentDir,
            sp.GetRequiredService<ILogger<JsonRedisReadCache>>()));
        services.AddSingleton<IRedisKeyReadService>(sp => new RedisKeyReadService(
            sp.GetRequiredService<IRedisConnectionPool>(),
            sp.GetRequiredService<IRedisReadCache>(),
            sp.GetRequiredService<ILogger<RedisKeyReadService>>()));

        // ES gets the Redis treatment (pooled transport + service). The one cached read
        // is the document count of an opened date family (ElasticsearchDocCountCache). The client cache is
        // invalidated on PUT/DELETE of the connection, like the Redis pool.
        services.AddSingleton<IElasticsearchClientCache>(sp =>
            new ElasticsearchClientCache(logger: sp.GetService<ILogger<ElasticsearchClientCache>>()));
        services.AddSingleton<IElasticsearchReadService>(sp => new ElasticsearchReadService(
            sp.GetRequiredService<IElasticsearchClientCache>(),
            sp.GetRequiredService<ILogger<ElasticsearchReadService>>()));
        services.AddSingleton(sp => new ElasticsearchDocCountCache(
            sp.GetRequiredService<IElasticsearchReadService>().CountDocsByIndexAsync,
            TimeProvider.System,
            sp.GetService<ILogger<ElasticsearchDocCountCache>>()));
        services.AddSingleton<IMongoClientCache>(_ => new MongoClientCache());
        services.AddSingleton<IMongoReadService, MongoReadService>();
        services.AddSingleton<IMongoWriteService, MongoWriteService>();
        services.AddSingleton<IRabbitMqManagementService>(sp => new RabbitMqManagementService(
            sp.GetRequiredService<IHttpClientFactory>()));

        services.AddSingleton(sp => new AppSettingsConnectionScanner(
            AppSettingsSourceResolver.Resolve(sp.GetRequiredService<IHostEnvironment>().ContentRootPath),
            sp.GetRequiredService<ILogger<AppSettingsConnectionScanner>>()));

        services.AddSingleton<DatabaseConnectionImporter>();

        var chatDataDir = Path.Combine(globalAgentDir, "chats");
        var chatLegacyDir = Path.Combine(legacyProjectDir, "agent-chats");
        var chatLegacyDir2 = Path.Combine(legacyConfigDir, "agent-chats");
        services.AddSingleton(sp => new BackendChatStore(
            chatDataDir,
            sp.GetRequiredService<ILogger<BackendChatStore>>(),
            !isTestIsolation && Directory.Exists(chatLegacyDir) ? chatLegacyDir : (!isTestIsolation ? chatLegacyDir2 : null)));
        services.AddSingleton<BackendFileTools>();
        services.AddSingleton<HostBrowseService>();
        services.AddSingleton<IGitConfigReader, GitConfigReader>();
        services.AddSingleton<GitIdentityService>();
        services.AddHttpClient();
        services.AddScoped<IProviderClient, HttpProviderClient>();
        services.AddSingleton(sp => new ModelSizeCatalog(
            sp.GetRequiredService<IHttpClientFactory>(),
            globalAgentDir,
            sp.GetRequiredService<ILogger<ModelSizeCatalog>>()));
        services.AddHttpClient(MeaiChatGateway.HttpClientName).RemoveAllLoggers();
        services.AddScoped<IChatGateway, MeaiChatGateway>();
        services.AddSingleton<IClaudeCodeProcess, ClaudeCodeProcess>();
        services.AddSingleton(new ClaudeCodeLocator(
            () => Environment.GetEnvironmentVariable("PATH"),
            () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        services.AddSingleton<ClaudeCodeStatusReader>();
        services.AddSingleton<ClaudeCodeModelReader>();
        services.AddSingleton<IClaudeTurnRunner, ClaudeTurnRunner>();
        services.AddSingleton<ClaudePermissionRegistry>();
        services.AddSingleton<IClaudePermissionAddress, ClaudePermissionAddress>();
        services.AddSingleton(sp => new ClaudeTurnFileStore(
            globalAgentDir,
            Path.GetTempPath(),
            sp.GetRequiredService<ILogger<ClaudeTurnFileStore>>()));
        services.AddSingleton<IClaudeCodeEngine, ClaudeCodeEngine>();
        services.AddSingleton<ClaudeCodeInstaller>();
        // Ends a running installer when the backend closes.
        services.AddHostedService(sp => sp.GetRequiredService<ClaudeCodeInstaller>());
        services.AddElingAgentTools();
        // Process-wide: the request that answers an approval is not the one that waits for it.
        services.AddSingleton(sp => new AllowRuleStore(
            CentralAgentDirectory.Resolve(),
            sp.GetRequiredService<ILogger<AllowRuleStore>>()));
        services.AddSingleton<CommandAllowRules>();
        services.AddSingleton<AgentApprovalBroker>();
        services.AddSingleton<AgentTurnGate>();
        services.AddScoped<AgentTurnService>();

        if (isOwnerMode)
        {
            services.AddHostedService<ClaudeTurnCleanupService>();

            services.AddSingleton(sp => new SqlFileBroadcaster(
                sp.GetRequiredService<ISqlFileStore>()));

            services.AddSingleton<RuntimeDirWatcher>(sp => new RuntimeDirWatcher(
                sp.GetRequiredService<RuntimeRegistry>().UserScope.RuntimeDirectory,
                sp.GetRequiredService<MemoryChangeBroadcaster>(),
                sp.GetRequiredService<ILogger<RuntimeDirWatcher>>()));
            services.AddSingleton<CodebaseDirWatcher>(sp => new CodebaseDirWatcher(
                Eling.Core.Scope.ElingPaths.ResolveCodebaseDir(),
                sp.GetRequiredService<MemoryChangeBroadcaster>(),
                sp.GetRequiredService<ILogger<CodebaseDirWatcher>>()));

            // The database registry is one shared file that every eling process
            // writes, so a connection added by the agent (db_import_connections),
            // by another browser tab, or by a peer has to reach the dashboard
            // without waiting for somebody to press Refresh.
            services.AddSingleton(sp => new DatabaseRegistryWatcher(
                CentralAgentDirectory.Resolve(),
                sp.GetRequiredService<MemoryChangeBroadcaster>(),
                sp.GetRequiredService<ILogger<DatabaseRegistryWatcher>>()));

            // Machine-global catalog: any process (or external tool) can write it, so
            // the owner reconciles the index on a 1 s dirty drain and pushes "skills".
            services.AddSingleton(sp => new SkillCatalogDirWatcher(
                sp.GetRequiredService<ISkillCatalogScanner>(),
                sp.GetRequiredService<MemoryChangeBroadcaster>(),
                () =>
                [
                    SkillCatalogPaths.SkillsDirectory,
                    .. sp.GetRequiredService<ISkillSourceProvider>().GetSources().Select(s => s.RootPath),
                ],
                logger: sp.GetService<ILogger<SkillCatalogDirWatcher>>()));

            // Periodic store refresh: fetches only the repositories that opted
            // into auto-sync, rescans the index and broadcasts the skills topic.
            // ELING_SKILL_STORE_AUTOSYNC_MINUTES tunes the interval (0 disables).
            // Registered only when the store itself is registered - a host
            // without the skill subsystem must not fail activating it.
            if (services.Any(d => d.ServiceType == typeof(ISkillStoreService)))
            {
                services.AddHostedService<SkillStoreAutoSyncService>();
            }

            // Debounced backup after Apiker or global-memory changes; the
            // manual endpoints share the same service and semaphore.
            services.AddHostedService<DataBackupAutoSyncService>();

            // The machine-global lease file is also a change signal: a peer
            // may relay its mutation to a different dashboard port, leaving
            // this owner's SSE stream silent. Watch the shared file so every
            // on-disk write wakes the lease panel regardless of which process
            // made it. The in-proc HTTP loopback below stays for the fast path.
            services.AddSingleton(sp => new CommitLeaseFileWatcher(
                sp.GetRequiredService<MemoryChangeBroadcaster>(),
                logger: sp.GetService<ILogger<CommitLeaseFileWatcher>>()));

            // One supervisor per machine enforces the restart policies; it is
            // started by DashboardRoutes in owner mode only.
            services.AddSingleton(sp => new ShellJobSupervisor(
                sp.GetRequiredService<ShellJobStore>(),
                sp.GetRequiredService<ShellJobLauncher>(),
                sp.GetRequiredService<ShellGuard>(),
                sp.GetService<ILogger<ShellJobSupervisor>>()));

            // Mirrors what AppServices.Create and the MCP host do when the
            // dashboard port is known: anything in this process that injects
            // ICommitLeaseChangeNotifier relays mutations to the owner over HTTP
            // (a self-loopback when this process owns the port). With no port
            // known, no notifier is registered — same as AppServices with an
            // unknown port. The standalone lease store above still pushes
            // in-proc through the broadcaster either way.
            if (isOwnerMode && coordinatorPort is int relayPort)
            {
                services.AddSingleton<ICommitLeaseChangeNotifier>(
                    _ => new HttpCoordinatorCommitLeaseChangeNotifier(relayPort));
            }

            // The SSE channel for the commit-lease panel: subscribers get the
            // current snapshot on connect, then a fresh one on every store
            // change (in-proc mutations via this process's notifier, or a
            // peer's mutation relayed as the "commit-lease" topic on the
            // memory broadcaster). The frame is machine-global — every
            // browser renders all checkouts and narrows selection
            // client-side — so the payload carries checkout = null with
            // per-row checkouts.
            services.AddSingleton(sp => new Services.CommitLeaseBroadcaster(
                ct => Eling.Backend.Dtos.CommitLeaseSnapshotDto.BuildAcrossCheckoutsAsync(
                    sp.GetRequiredService<ICommitLeaseStore>(),
                    branch: null,
                    TimeProvider.System,
                    ct),
                sp.GetRequiredService<ILogger<Services.CommitLeaseBroadcaster>>(),
                sp.GetService<MemoryChangeBroadcaster>()));

            // The typed channel the notification feed streams from; both the
            // store's in-proc change notifier and the file watcher publish
            // through it.
            services.AddSingleton(sp => new NotificationBroadcaster(
                ct => sp.GetRequiredService<INotificationStore>().ListAsync(JsonNotificationStore.MaxEntries, ct: ct),
                sp.GetRequiredService<ILogger<NotificationBroadcaster>>()));
            services.AddSingleton<INotificationChangeNotifier>(sp => sp.GetRequiredService<NotificationBroadcaster>());
            services.AddSingleton(sp => new NotificationFileWatcher(
                sp.GetRequiredService<NotificationBroadcaster>(),
                logger: sp.GetService<ILogger<NotificationFileWatcher>>()));

            // Approval changes are signal-only: the queue file is shared and a
            // waiting request rewrites it every 400 ms, so the content-aware
            // watcher decides what is worth a frame.
            services.AddSingleton<ToolApprovalBroadcaster>();
            services.AddSingleton(sp => new ToolApprovalChangeWatcher(
                sp.GetRequiredService<ToolApprovalBroadcaster>(),
                logger: sp.GetService<ILogger<ToolApprovalChangeWatcher>>()));
            // Apiker requests ride the same stream; the watcher checks the queue
            // itself, since nothing polls it any more.
            services.AddSingleton(sp => new ApikerApprovalChangeWatcher(
                ApikerApprovalStore.For(sp.GetRequiredService<JsonApikerStore>().StorageDirectory),
                sp.GetRequiredService<ToolApprovalBroadcaster>(),
                logger: sp.GetService<ILogger<ApikerApprovalChangeWatcher>>()));

            // Browser push: one VAPID identity (environment override or a
            // persisted pair) plus the dispatcher that turns new attention
            // entries into pushes. ELING_WEB_PUSH_DISABLED=1 turns it off.
            var webPushOptions = WebPushOptions.Resolve(globalAgentDir);
            if (webPushOptions is not null)
            {
                services.AddSingleton(webPushOptions);
                services.AddSingleton<IWebPushSender, WebPushSender>();
                services.AddSingleton<WebPushDispatcher>();
            }

            services.AddSingleton<Services.RuntimeMetricsSampler>();
            services.AddSingleton(sp => new Services.RuntimeMetricsBroadcaster(
                sp.GetRequiredService<Services.RuntimeMetricsSampler>(),
                sp.GetRequiredService<ILogger<Services.RuntimeMetricsBroadcaster>>()));

            UpdateServices.Add(services, context.UserScope);
        }
        services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.Converters.Add(new MemoryIdJsonConverter());
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });

        var mvc = services.AddControllers().AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.JsonSerializerOptions.Converters.Add(new MemoryIdJsonConverter());
            options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });

        if (Assembly.GetEntryAssembly() != typeof(GitIdentityService).Assembly)
        {
            mvc.AddApplicationPart(typeof(GitIdentityService).Assembly);
        }
    }
}
