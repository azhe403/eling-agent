using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The "Enable write access" dialog: the same per-operation switches the Databases
/// form has, starting from what the connection already allows, with the risk spelled
/// out before confirming. Saving is handed to the owner, which reloads the page.
/// </summary>
public sealed class EnableWriteDialogViewModel : ViewModelBase
{
    private readonly Func<IReadOnlyDictionary<string, object?>, Task<string?>> _save;
    private readonly Action _close;
    private bool _isBusy;
    private string _failure = "";

    public EnableWriteDialogViewModel(
        ApprovalConnectionDto connection,
        Func<IReadOnlyDictionary<string, object?>, Task<string?>> save,
        Action close)
    {
        Connection = connection;
        _save = save;
        _close = close;
        Toggles = BuildToggles();
        ConfirmCommand = ReactiveCommand.CreateFromTask(ConfirmAsync);
        CancelCommand = ReactiveCommand.Create(close);
    }

    public ApprovalConnectionDto Connection { get; }

    public IReadOnlyList<PermissionToggleViewModel> Toggles { get; }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ConfirmCommand { get; }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelCommand { get; }

    public string Title => $"Enable write access for {Connection.Name ?? Connection.Id}?";

    public string Description => Connection switch
    {
        { IsRedis: true } =>
            "Agents may then set, expire or delete one exact key at a time on this connection. Each call still waits for your approval unless you open an auto-allow grant; a granted operation runs without you seeing the key first, and a granted delete removes it without asking. A read-only connection refuses every change, whatever is enabled here.",
        { IsRabbitMq: true } =>
            "Agents may then publish to queues and exchanges on this connection, and consume from queues. Each publish still waits for your approval unless you open an auto-allow grant. A consume always waits for your approval, and its messages are removed once read.",
        _ =>
            "Agents may then run these operations on the connection. Each call still waits for your approval unless you open an auto-allow grant - and with a grant the agent writes without you seeing the statement first.",
    };

    public bool HasReadOnlyNote => Connection.ReadOnly;

    public string ReadOnlyNote =>
        $"This connection is read-only. Confirming also turns off Read-only for {Connection.Name ?? Connection.Id}, so these switches can take effect.";

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isBusy, value);
            this.RaisePropertyChanged(nameof(CanConfirm));
            this.RaisePropertyChanged(nameof(ConfirmText));
        }
    }

    /// <summary>Confirming needs at least one switch on, and nothing in flight.</summary>
    public bool CanConfirm => !IsBusy && Toggles.Any(toggle => toggle.IsOn);

    public string ConfirmText => IsBusy ? "Saving" : "Enable writes";

    public string Failure
    {
        get => _failure;
        private set
        {
            this.RaiseAndSetIfChanged(ref _failure, value);
            this.RaisePropertyChanged(nameof(HasFailure));
        }
    }

    public bool HasFailure => !string.IsNullOrEmpty(Failure);

    /// <summary>
    /// The permission body the Databases endpoint takes: each switch as its field, and
    /// readOnly:false only when the connection is read-only, since the flags alone would not take effect.
    /// </summary>
    private async Task ConfirmAsync()
    {
        if (!CanConfirm) return;

        IsBusy = true;
        Failure = "";
        try
        {
            var body = new Dictionary<string, object?>();
            foreach (var toggle in Toggles) body[toggle.Key] = toggle.IsOn;
            if (Connection.ReadOnly) body["readOnly"] = false;

            var error = await _save(body);
            if (error is null)
            {
                _close();
            }
            else
            {
                Failure = error;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private IReadOnlyList<PermissionToggleViewModel> BuildToggles()
    {
        var toggles = new List<PermissionToggleViewModel>();
        void Add(string key, string label, bool isOn) =>
            toggles.Add(new PermissionToggleViewModel(key, label, isOn, () => this.RaisePropertyChanged(nameof(CanConfirm))));

        if (Connection.IsRedis)
        {
            Add("allowRedisSet", "Set", Connection.AllowRedisSet);
            Add("allowRedisExpire", "Expire", Connection.AllowRedisExpire);
            Add("allowRedisDelete", "Delete", Connection.AllowRedisDelete);
        }
        else if (Connection.IsRabbitMq)
        {
            Add("allowRabbitMqPublish", "Publish", Connection.AllowRabbitMqPublish);
            Add("allowRabbitMqConsume", "Consume", Connection.AllowRabbitMqConsume);
        }
        else
        {
            Add("allowAgentInsert", "Insert", Connection.AllowAgentInsert);
            Add("allowAgentUpdate", "Update", Connection.AllowAgentUpdate);
            Add("allowAgentDelete", "Delete", Connection.AllowAgentDelete);
            // MongoDB has document writes only.
            if (Connection.IsMongo) return toggles;
            Add("allowAgentDdl", "Create / alter", Connection.AllowAgentDdl);
            Add("allowAgentDrop", "Drop", Connection.AllowAgentDrop);
        }

        return toggles;
    }
}
