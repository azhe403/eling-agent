using System.Text;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Dtos;

namespace Eling.Backend.Agent.Services;

/// <summary>The state of one running turn. A null <see cref="OnEvent"/> means nobody is listening, so nothing can be asked.</summary>
public sealed class AgentTurn(
    ChatRecord chat,
    IReadOnlyList<IAgentTool> tools,
    ResolvedProvider provider,
    ApprovalMode approvalMode,
    Func<TurnStreamEvent, Task>? onEvent)
{
    public ChatRecord Chat { get; } = chat;

    public IReadOnlyList<IAgentTool> Tools { get; } = tools;

    public ResolvedProvider Provider { get; } = provider;

    public ApprovalMode ApprovalMode { get; } = approvalMode;

    public Func<TurnStreamEvent, Task>? OnEvent { get; } = onEvent;

    /// <summary>Calls handled so far, counted against the limit whether they ran, failed or were denied.</summary>
    public List<ToolCallDto> Calls { get; } = [];

    /// <summary>Text of the assistant message in progress, not yet stored.</summary>
    public StringBuilder StreamedText { get; } = new();

    public Task EmitAsync(TurnStreamEvent ev) => OnEvent?.Invoke(ev) ?? Task.CompletedTask;
}
