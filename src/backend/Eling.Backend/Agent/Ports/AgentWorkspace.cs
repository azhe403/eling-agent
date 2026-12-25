using Eling.Backend.Mcp.Tools;
using Eling.Core.Codebase;
using Eling.Core.FileSystem;
using Eling.Core.Recall;

namespace Eling.Backend.Agent.Ports;

/// <summary>
/// Everything a turn needs that depends on the chat's workspace. Built per turn and never shared,
/// so concurrent turns in different workspaces cannot affect each other or the MCP services.
/// </summary>
public sealed record AgentWorkspace(
    string Root,
    IFileSystemService FileSystem,
    FileSystemTools FileTools,
    CodebaseIndexService CodebaseIndex,
    CodebaseSearchTool CodebaseSearch,
    IRecallService Recall,
    RecallTool RecallTool,
    MemoryReadTool MemoryRead,
    MemoryWriteTool MemoryWrite);
