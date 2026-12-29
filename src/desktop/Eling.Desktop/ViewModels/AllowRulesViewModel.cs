using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The saved allow patterns of the backend; they apply to every workspace.</summary>
public sealed class AllowRulesViewModel(ElingApiClient apiClient) : ReactiveObject
{
    private int _loads;
    private string _status = "";

    public ObservableCollection<AllowRuleRow> Items { get; } = [];

    /// <summary>Why the list shows nothing; empty when it has rows.</summary>
    public string Status
    {
        get => _status;
        private set => this.RaiseAndSetIfChanged(ref _status, value);
    }

    public async Task LoadAsync()
    {
        var load = ++_loads;
        Items.Clear();
        Status = "Loading...";
        var patterns = await apiClient.GetAllowRulesAsync();
        if (load != _loads) return;
        Items.Clear();
        foreach (var pattern in patterns ?? [])
        {
            Items.Add(new AllowRuleRow(pattern, RemoveAsync));
        }

        Status = patterns is null ? "Could not load the saved patterns."
            : Items.Count == 0 ? "No saved patterns."
            : "";
    }

    private async Task RemoveAsync(string pattern)
    {
        if (await apiClient.RemoveAllowRuleAsync(pattern))
        {
            await LoadAsync();
        }
        else
        {
            Status = "Could not remove the pattern.";
        }
    }
}
