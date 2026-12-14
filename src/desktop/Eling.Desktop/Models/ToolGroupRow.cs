using System.Collections.Generic;
using System.Linq;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One tool group card: its members and the aggregate switch state.</summary>
public sealed class ToolGroupRow : ReactiveObject
{
    public ToolGroupRow(string key, IReadOnlyList<ToolRow> members)
    {
        Key = key;
        Members = members;
        Title = ToolGroupCatalog.TitleOf(key);
        Description = ToolGroupCatalog.DescriptionOf(key);
    }

    public string Key { get; }
    public string Title { get; }
    public string Description { get; }
    public IReadOnlyList<ToolRow> Members { get; }

    public string CountText => Members.Count.ToString();

    public bool HasToggleable => Members.Any(member => !member.IsProtected);

    /// <summary>True when every toggleable member is on, false when none is, null when mixed.</summary>
    public bool? MasterCheckState
    {
        get
        {
            var toggleable = Members.Where(member => !member.IsProtected).ToList();
            if (toggleable.Count == 0) return false;
            var enabled = toggleable.Count(member => member.Enabled);
            return enabled == 0 ? false : enabled == toggleable.Count ? true : null;
        }
    }

    public bool IsMixed => MasterCheckState is null;

    public string EnabledText =>
        $"{Members.Count(member => !member.IsProtected && member.Enabled)}/{Members.Count(member => !member.IsProtected)} on";

    public void Refresh()
    {
        this.RaisePropertyChanged(nameof(MasterCheckState));
        this.RaisePropertyChanged(nameof(IsMixed));
        this.RaisePropertyChanged(nameof(EnabledText));
    }
}
