using System;
using System.Threading;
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
    private bool _isRenaming;
    private bool _isRemoveAsked;
    private string _renameText = "";
    private bool _hasAccessToken;
    private bool _isEditingToken;
    private string _tokenClientIdText = "";
    private string _tokenSecretText = "";
    private bool _isTestingToken;
    private int _tokenEditVersion;
    private readonly PingHistory _ping = new();
    private int _isProbing;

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

    /// <summary>The sidebar can cut a long name, so the tooltip has all of it.</summary>
    public string SidebarTip
    {
        get
        {
            var tip = Name == AddressDisplay ? Name : $"{Name}\n{AddressDisplay}";
            return _ping.Summary.Length == 0 ? tip : $"{tip}\n{_ping.Summary}";
        }
    }

    /// <summary>The last ping, such as "12 ms"; empty while the instance does not answer.</summary>
    public string LatencyText => _ping.Text;

    public string LatencyColor => _ping.Color;

    public bool HasLatency => _ping.Text.Length > 0;

    /// <summary>The address as Settings shows it, below the name.</summary>
    public string AddressDescription => _model.IsLocal ? "The backend on this machine" : AddressDisplay;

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

    /// <summary>The status dot's fill: green online, red offline, amber when Access refuses the token, grey unknown.</summary>
    public string StatusColor => Status switch
    {
        InstanceStatus.Online => "#22c55e",
        InstanceStatus.Offline => "#ef4444",
        InstanceStatus.AccessRefused => "#f59e0b",
        InstanceStatus.AccessRequired => "#f59e0b",
        _ => "#6b7280",
    };

    public bool IsActive
    {
        get => _isActive;
        private set => this.RaiseAndSetIfChanged(ref _isActive, value);
    }

    public bool CanRemove => !_model.IsLocal;

    /// <summary>The rename box of this row is open.</summary>
    public bool IsRenaming
    {
        get => _isRenaming;
        internal set => this.RaiseAndSetIfChanged(ref _isRenaming, value);
    }

    public string RenameText
    {
        get => _renameText;
        set => this.RaiseAndSetIfChanged(ref _renameText, value);
    }

    /// <summary>Removing a configured backend cannot be undone, so the first click only asks.</summary>
    public bool IsRemoveAsked
    {
        get => _isRemoveAsked;
        internal set => this.RaiseAndSetIfChanged(ref _isRemoveAsked, value);
    }

    public string RemoveQuestion => $"Remove “{Name}” from this app? The backend itself is not changed.";

    /// <summary>Only a remote instance can take an Access token.</summary>
    public bool CanHaveAccessToken => !_model.IsLocal;

    /// <summary>A remote row whose Access token is stored. The secret itself is never shown.</summary>
    public bool HasAccessToken
    {
        get => _hasAccessToken;
        internal set => this.RaiseAndSetIfChanged(ref _hasAccessToken, value);
    }

    /// <summary>The token editor is open. Opening or closing it invalidates any test still running.</summary>
    public bool IsEditingToken
    {
        get => _isEditingToken;
        internal set
        {
            _tokenEditVersion++;
            this.RaiseAndSetIfChanged(ref _isEditingToken, value);
            this.RaisePropertyChanged(nameof(ShowInstanceTest));
        }
    }

    /// <summary>The row's top Test button; hidden while the token editor is open.</summary>
    public bool ShowInstanceTest => !_isEditingToken;

    /// <summary>A token test is running; its buttons are disabled meanwhile.</summary>
    public bool IsTestingToken
    {
        get => _isTestingToken;
        internal set => this.RaiseAndSetIfChanged(ref _isTestingToken, value);
    }

    /// <summary>Changes each time the editor opens, closes or a field changes, so a late test result can be dropped.</summary>
    internal int TokenEditVersion => _tokenEditVersion;

    public string TokenClientIdText
    {
        get => _tokenClientIdText;
        set
        {
            if (_tokenClientIdText == value) return;
            _tokenEditVersion++;
            TokenMessage.Clear();
            this.RaiseAndSetIfChanged(ref _tokenClientIdText, value);
        }
    }

    /// <summary>The secret typed into the editor; blank keeps the stored secret when saving.</summary>
    public string TokenSecretText
    {
        get => _tokenSecretText;
        set
        {
            if (_tokenSecretText == value) return;
            _tokenEditVersion++;
            TokenMessage.Clear();
            this.RaiseAndSetIfChanged(ref _tokenSecretText, value);
        }
    }

    /// <summary>The result of this row's own buttons.</summary>
    public ControlMessage Message { get; } = new();

    /// <summary>Errors of the Access token editor, shown inside it.</summary>
    public ControlMessage TokenMessage { get; } = new();

    internal void Rename(string name)
    {
        _model = _model with { Name = name };
        this.RaisePropertyChanged(nameof(Model));
        this.RaisePropertyChanged(nameof(Name));
        this.RaisePropertyChanged(nameof(SidebarTip));
        this.RaisePropertyChanged(nameof(RemoveQuestion));
    }

    internal void SetActive(bool active) => IsActive = active;

    internal bool TryBeginProbe() => Interlocked.Exchange(ref _isProbing, 1) == 0;

    internal void EndProbe() => Interlocked.Exchange(ref _isProbing, 0);

    internal void UpdateStatus(InstanceStatus status)
    {
        Status = status;
        if (status == InstanceStatus.Online && Connection.LatencyMs is { } milliseconds)
        {
            _ping.Add(milliseconds, DateTime.Now);
        }
        else
        {
            _ping.Clear();
        }

        this.RaisePropertyChanged(nameof(LatencyText));
        this.RaisePropertyChanged(nameof(LatencyColor));
        this.RaisePropertyChanged(nameof(HasLatency));
        this.RaisePropertyChanged(nameof(SidebarTip));
    }
}
