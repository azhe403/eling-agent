using Eling.Desktop.Services;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One row of the instance catalog: the stored entry, its live connection, and
/// the display state (status dot, active highlight) the sidebar and Settings bind to.
/// </summary>
public sealed class InstanceRowViewModel : ReactiveObject
{
    private ElingInstance _model;
    private InstanceStatus _status;
    private bool _isActive;

    public InstanceRowViewModel(ElingInstance model, InstanceConnection connection, bool isActive = false)
    {
        _model = model;
        Connection = connection;
        _status = connection.Status;
        _isActive = isActive;
    }

    public ElingInstance Model => _model;

    public string Name => _model.Name;

    /// <summary>"This PC" for the local row, the stored address otherwise.</summary>
    public string AddressDisplay => _model.IsLocal ? "This PC" : _model.Url ?? "";

    public InstanceConnection Connection { get; }

    public InstanceStatus Status
    {
        get => _status;
        private set
        {
            this.RaiseAndSetIfChanged(ref _status, value);
            this.RaisePropertyChanged(nameof(StatusColor));
        }
    }

    /// <summary>The status dot's fill: green online, red offline, grey unknown.</summary>
    public string StatusColor => Status switch
    {
        InstanceStatus.Online => "#22c55e",
        InstanceStatus.Offline => "#ef4444",
        _ => "#6b7280",
    };

    public bool IsActive
    {
        get => _isActive;
        private set => this.RaiseAndSetIfChanged(ref _isActive, value);
    }

    internal void Rename(string name)
    {
        _model = _model with { Name = name };
        this.RaisePropertyChanged(nameof(Model));
        this.RaisePropertyChanged(nameof(Name));
    }

    internal void SetActive(bool active) => IsActive = active;

    internal void UpdateStatus(InstanceStatus status) => Status = status;
}
