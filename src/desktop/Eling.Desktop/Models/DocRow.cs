using System;
using Eling.Desktop.Formatting;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One document as the list and the head of the reader show it.</summary>
public sealed class DocRow : ReactiveObject
{
    private bool _isSelected;

    public DocRow(DocItemDto item)
    {
        Item = item;
        TimeText = DocText.Ago(item.MTime, DateTimeOffset.UtcNow);
    }

    public DocItemDto Item { get; }
    public string Id => Item.Key;
    public string Title => Item.Title;
    public string Path => Item.Path;
    public string Workspace => Item.WorkspaceId;
    public string WorkspaceHelp => $"workspace: {Item.WorkspaceId}";
    public string Topic => Item.Topic ?? "";
    public bool HasTopic => Topic.Length > 0;
    public string KindText => Item.Kind;
    public string TimeText { get; }
    public bool HasTime => TimeText.Length > 0;
    public bool IsArchived => Item.Archived;
    public string StatusText => DocText.Status(Item.Kind, Item.Status);
    public bool IsGood => StatusText is "Active" or "Approved";
    public bool IsDone => StatusText == "Completed";
    public bool IsChecked => IsGood || IsDone;
    public bool IsRetired => StatusText is "Superseded" or "Archived";
    public bool IsSpec => Item.Kind == "Spec";
    public bool IsPlan => Item.Kind == "Plan";
    public bool IsDocKind => Item.Kind == "Doc";
    public bool IsWaiting => StatusText is "Proposed" or "Draft";
    public bool IsRejected => StatusText == "Rejected";
    public bool HasOrder => Item.Order > 0;
    public string OrderText => $"order: {Item.Order}";
    public bool HasSteps => Item.StepsTotal > 0;
    public string StepsText => $"· {Item.StepsDone}/{Item.StepsTotal} steps";
    public double Progress => HasSteps ? 100.0 * Item.StepsDone / Item.StepsTotal : 0;
    public string SupersededBy => Item.SupersededBy ?? "";
    public bool IsSuperseded => SupersededBy.Length > 0;
    public bool HasFrontMatterError => Item.FrontMatterError;
    public string FrontMatterErrorText => $"Front-matter error: {Item.FrontMatterErrorMessage}";

    public bool IsSelected { get => _isSelected; set => this.RaiseAndSetIfChanged(ref _isSelected, value); }
}
