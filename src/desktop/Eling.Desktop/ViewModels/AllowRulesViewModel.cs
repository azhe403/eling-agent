using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The saved allow patterns of the backend; they apply to every workspace. The Settings page adds, edits and
/// removes them; the chat's Rules list shows the same list. The server sorts it, and it is never re-sorted here.
/// </summary>
public sealed class AllowRulesViewModel(ElingApiClient apiClient) : ReactiveObject
{
    private const string NoneSaved = "No saved patterns yet. Commands ask until you save one.";
    private const string Unsupported = "This backend predates allow patterns, so they cannot be read or changed here. Update Eling to manage them.";
    private const string CannotSave = "This backend cannot save patterns yet. Update Eling to change them here.";

    private int _loads;
    private string _status = "";
    private bool _isUnsupported;
    private string _newPattern = "";

    public ObservableCollection<AllowRuleRow> Items { get; } = [];

    /// <summary>Why the list shows nothing or cannot change; empty when it has rows.</summary>
    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    /// <summary>The backend has no allow pattern routes: nothing can be added, edited or removed.</summary>
    public bool IsUnsupported
    {
        get => _isUnsupported;
        private set => this.RaiseAndSetIfChanged(ref _isUnsupported, value);
    }

    public string NewPattern
    {
        get => _newPattern;
        set => this.RaiseAndSetIfChanged(ref _newPattern, value);
    }

    /// <summary>The reason a new pattern was refused, shown beside the field.</summary>
    public ControlMessage AddMessage { get; } = new();

    public async Task LoadAsync()
    {
        var load = ++_loads;
        Items.Clear();
        Status = "Loading...";
        var listing = await apiClient.GetAllowRulesAsync();
        if (load != _loads) return;
        IsUnsupported = listing.IsUnsupported;
        Items.Clear();
        foreach (var pattern in listing.Patterns ?? [])
        {
            Items.Add(new AllowRuleRow(pattern, RemoveAsync, SaveEditAsync));
        }

        Status = listing.Patterns is null
            ? (listing.IsUnsupported ? Unsupported : "Could not load the saved patterns.")
            : Items.Count == 0 ? NoneSaved
            : "";
    }

    public async Task AddAsync()
    {
        var call = await apiClient.AddAllowRuleAsync(NewPattern.Trim());
        if (call.Outcome == AllowRuleOutcome.Saved)
        {
            NewPattern = "";
            AddMessage.Clear();
            await LoadAsync();
            return;
        }

        AddMessage.Error(Explain(call));
    }

    private async Task SaveEditAsync(AllowRuleRow row)
    {
        var call = await apiClient.EditAllowRuleAsync(row.Pattern, row.EditText.Trim());
        if (call.Outcome == AllowRuleOutcome.Saved)
        {
            await LoadAsync();
            return;
        }

        row.EditMessage.Error(Explain(call));
    }

    private async Task RemoveAsync(AllowRuleRow row)
    {
        if (await apiClient.RemoveAllowRuleAsync(row.Pattern))
        {
            await LoadAsync();
        }
        else
        {
            Status = "Could not remove the pattern.";
        }
    }

    private static string Explain(AllowRuleCall call) => call.Outcome switch
    {
        AllowRuleOutcome.Unsupported => CannotSave,
        _ => call.Message
    };
}
