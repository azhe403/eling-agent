using Eling.Backend.Agent.Ports;
using Eling.Backend.FileSystem;
using Eling.Backend.Mcp.Tools;
using Eling.Core.Codebase;
using Eling.Core.Memory;
using Eling.Core.Recall;

namespace Eling.Backend.Tests;

/// <summary>Real file tools in the requested workspace, with the recall and memory the test supplies.</summary>
internal sealed class AgentStubWorkspaceFactory(IRecallService recall, IMemoryService memory) : IAgentWorkspaceFactory
{
    public AgentWorkspace Create(string root)
    {
        var fileSystem = new FileSystemService(root);
        var codebase = new CodebaseIndexService(root, new SqliteCodebaseIndex(Path.Combine(root, "no-index.db")));
        return new AgentWorkspace(
            root,
            fileSystem,
            new FileSystemTools(fileSystem),
            codebase,
            new CodebaseSearchTool(codebase),
            recall,
            new RecallTool(recall, cwd: root),
            new MemoryReadTool(memory),
            new MemoryWriteTool(memory));
    }
}
