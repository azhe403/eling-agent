using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Apiker page: the module tree on the left and the selected module's
/// settings on the right. The dashboard page is the reference.
/// </summary>
public class ApikerViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<ApikerViewModel> _logger;
    private ApikerTreeRow? _selectedModule;
    private bool _loading;
    private string _statusMessage = "";
    private bool _statusIsError;

    public ApikerViewModel(
        ElingApiClient apiClient,
        ILogger<ApikerViewModel> logger)
    {
        _apiClient = apiClient;
        _logger = logger;

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
    }

    public ObservableCollection<ApikerTreeRow> ModuleRows { get; } = [];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }

    public ApikerTreeRow? SelectedModule
    {
        get => _selectedModule;
        set
        {
            if (ReferenceEquals(_selectedModule, value)) return;
            this.RaiseAndSetIfChanged(ref _selectedModule, value);
            this.RaisePropertyChanged(nameof(HasSelection));
            this.RaisePropertyChanged(nameof(SelectedTitle));
        }
    }

    public bool Loading
    {
        get => _loading;
        private set => this.RaiseAndSetIfChanged(ref _loading, value);
    }

    public bool HasSelection => SelectedModule is not null;

    public string SelectedTitle => SelectedModule?.Label ?? "Select a module";

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _statusMessage, value);
            this.RaisePropertyChanged(nameof(HasStatus));
        }
    }

    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    public bool StatusIsError
    {
        get => _statusIsError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _statusIsError, value);
            this.RaisePropertyChanged(nameof(StatusForeground));
        }
    }

    public string StatusForeground => StatusIsError ? "#ef4444" : "#4ade80";

    public async Task LoadAsync()
    {
        Loading = true;
        try
        {
            var tree = await _apiClient.GetApikerTreeAsync();
            if (tree is null)
            {
                SetStatus("Failed to load the Apiker tree.", true);
                return;
            }

            var selectedId = SelectedModule?.Id;
            ModuleRows.Clear();
            foreach (var row in ApikerTreeRow.Flatten(tree))
            {
                ModuleRows.Add(row);
            }

            SelectedModule = selectedId is null
                ? null
                : FindById(ModuleRows, selectedId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the Apiker tree");
            SetStatus($"Failed to load the Apiker tree: {ex.Message}", true);
        }
        finally
        {
            Loading = false;
        }
    }

    private static ApikerTreeRow? FindById(ObservableCollection<ApikerTreeRow> rows, string id)
    {
        foreach (var row in rows)
        {
            if (row.Id == id) return row;
        }

        return null;
    }

    private void SetStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusMessage = message;
    }
}
