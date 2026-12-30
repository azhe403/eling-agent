using Eling.Backend.Agent.Ports;
using Eling.Backend.Bootstrap;
using Eling.Backend.FileSystem;
using Eling.Backend.Mcp.Tools;
using Eling.Backend.Scope;
using Eling.Backend.Updates;
using Eling.Core.Audit;
using Eling.Core.Codebase;
using Eling.Core.FileSystem;
using Eling.Core.Memory;
using Eling.Core.Memory.Serialization;
using Eling.Core.Memory.Storage;
using Eling.Core.Recall;
using Eling.Core.Scope;
using Eling.Core.Skill;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Builds the workspace-dependent services of one turn. The process-wide singletons keep the root
/// the backend was launched in; only the global memory store, the skills and the policies are shared.
/// </summary>
public sealed class AgentWorkspaceFactory(
    [FromKeyedServices("global")] IMemoryStorage globalStorage,
    [FromKeyedServices("global")] IMemoryIndex globalIndex,
    IMemoryScopePolicy scopePolicy,
    IMemoryMerger memoryMerger,
    IMemoryChangeNotifier changeNotifier,
    IProjectScopePolicyStore scopePolicyStore,
    CodebaseIndexService launchedIndex,
    ILoggerFactory loggers,
    ISkillService? skills = null,
    ISemanticJudge? judge = null,
    ISemanticSummarizer? summarizer = null,
    IUpdateChecker? updateChecker = null,
    IAuditLogger? audit = null,
    RuntimeRegistry? runtimes = null,
    CodebaseWatcherService? watcher = null,
    UpdateSnoozeStore? updateSnooze = null) : IAgentWorkspaceFactory
{
    public AgentWorkspace Create(string root)
    {
        var fullRoot = Path.GetFullPath(root);
        var isLaunchedRoot = WorkspacePath.AreSame(fullRoot, launchedIndex.ProjectRoot);
        var fileSystem = new FileSystemService(fullRoot, logger: loggers.CreateLogger<FileSystemService>(), strict: true);
        var codebase = isLaunchedRoot
            ? launchedIndex
            : new CodebaseIndexService(
                fullRoot,
                new SqliteCodebaseIndex(
                    ElingPaths.ResolveCodebaseDbPath(fullRoot),
                    logger: loggers.CreateLogger<SqliteCodebaseIndex>()),
                loggers.CreateLogger<CodebaseIndexService>());

        var chain = ScopeChain.Discover(fullRoot);
        var levels = chain.Levels
            .Select(level => new ProjectLevel(level, CreateMemoryService(level.DataDirectory)))
            .ToList();
        var headDirectory = chain.Head?.DataDirectory
            ?? Path.Combine(fullRoot, ProjectScope.DataDirectoryName);
        var headMemory = levels.Count > 0 ? levels[0].Service : CreateMemoryService(headDirectory);
        var canonicalRoot = CanonicalProjectRoot.Resolve(fullRoot);
        var scopedMemory = new ScopedMemoryService(
            levels,
            CreateMemoryService(globalStorage, globalIndex),
            scopePolicy,
            memoryMerger,
            fullRoot,
            localService: CreateMemoryService(ElingPaths.ResolveProjectLocalDir(canonicalRoot)),
            canonicalRoot: canonicalRoot,
            auditLogger: audit,
            logger: loggers.CreateLogger<ScopedMemoryService>());
        var recall = new RecallService(
            scopedMemory,
            new FileSystemIntentionStorage(headDirectory),
            loggers.CreateLogger<RecallService>(),
            skills);

        return new AgentWorkspace(
            fullRoot,
            fileSystem,
            new FileSystemTools(fileSystem, loggers.CreateLogger<FileSystemTools>()),
            codebase,
            new CodebaseSearchTool(codebase, runtimes, loggers.CreateLogger<CodebaseSearchTool>(), audit),
            recall,
            new RecallTool(
                recall,
                loggers.CreateLogger<RecallTool>(),
                cwd: fullRoot,
                policyStore: scopePolicyStore,
                updateChecker: updateChecker,
                summarizer: summarizer,
                codebaseIndex: codebase,
                watcher: isLaunchedRoot ? watcher : null,
                updateSnooze: updateSnooze),
            new MemoryReadTool(headMemory, scopedMemory, loggers.CreateLogger<MemoryReadTool>()),
            new MemoryWriteTool(
                headMemory,
                scopedMemory,
                loggers.CreateLogger<MemoryWriteTool>(),
                changeNotifier,
                scopePolicyStore));
    }

    private MemoryService CreateMemoryService(string dataDirectory) =>
        CreateMemoryService(
            new FileSystemMemoryStorage(dataDirectory),
            new SqliteMemoryIndex(Path.Combine(dataDirectory, "memory.db")));

    private MemoryService CreateMemoryService(IMemoryStorage storage, IMemoryIndex index) =>
        new(storage, index, new SmartSaveOptions(), judge, loggers.CreateLogger<MemoryService>());
}
