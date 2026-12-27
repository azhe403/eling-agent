using System.Collections.Generic;
using Eling.Desktop.Formatting;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>What the card and the details of a lease show, whether it is held or ended.</summary>
public abstract class LeaseRow : ReactiveObject
{
    public abstract string LeaseId { get; }
    public abstract string CallerId { get; }
    public abstract string Checkout { get; }
    public abstract string Branch { get; }
    public abstract string Description { get; }
    public abstract string SinceText { get; }
    public abstract IReadOnlyList<string> Paths { get; }
    public abstract IReadOnlyList<LeaseDetail> Details { get; }

    public string Workspace => LeaseText.WorkspaceName(Checkout);
    public bool HasPaths => Paths.Count > 0;

    /// <summary>Time went on, so the texts that count changed.</summary>
    public abstract void Tick(double elapsedSeconds);

    protected void RefreshDetails()
    {
        foreach (var detail in Details) detail.Refresh();
    }
}
