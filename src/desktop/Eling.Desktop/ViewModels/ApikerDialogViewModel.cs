using System;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The one dialog of the Apiker page. A failure is shown in it and keeps what was typed.</summary>
public sealed class ApikerDialogViewModel : ViewModelBase
{
    private ApikerDialogSpec? _dialogSpec;
    private string _nameText = "";
    private string _commandText = "";
    private ApikerParentOption? _targetOption;
    private string _errorText = "";
    private bool _isBusy;

    public ApikerDialogSpec? Spec
    {
        get => _dialogSpec;
        private set
        {
            this.RaiseAndSetIfChanged(ref _dialogSpec, value);
            this.RaisePropertyChanged(nameof(HasMessage));
            this.RaisePropertyChanged(nameof(HasName));
            this.RaisePropertyChanged(nameof(HasTargets));
            this.RaisePropertyChanged(nameof(HasAlternative));
            this.RaisePropertyChanged(nameof(IsOpen));
        }
    }

    public bool IsOpen => Spec is not null;
    public bool HasMessage => Spec is { Message.Length: > 0 };
    public bool HasName => Spec is { NameLabel.Length: > 0 };
    public bool HasTargets => Spec is { Targets.Count: > 0 };
    public bool HasAlternative => Spec?.Alternative is not null;

    public string Name { get => _nameText; set => this.RaiseAndSetIfChanged(ref _nameText, value); }

    public string Command { get => _commandText; set => this.RaiseAndSetIfChanged(ref _commandText, value); }

    public ApikerParentOption? Target
    {
        get => _targetOption;
        set
        {
            this.RaiseAndSetIfChanged(ref _targetOption, value);
            this.RaisePropertyChanged(nameof(Warning));
            this.RaisePropertyChanged(nameof(HasWarning));
        }
    }

    public string Warning => Spec?.WarningFor(Target?.Id) ?? "";

    public bool HasWarning => Warning.Length > 0;

    public string Error
    {
        get => _errorText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _errorText, value);
            this.RaisePropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => Error.Length > 0;

    public bool IsBusy { get => _isBusy; private set => this.RaiseAndSetIfChanged(ref _isBusy, value); }

    public void Open(ApikerDialogSpec spec)
    {
        if (IsBusy) return;
        Error = "";
        Name = spec.Name;
        Command = "";
        Spec = spec;
        Target = null;
        foreach (var option in spec.Targets)
        {
            if (option.Id == spec.TargetId) Target = option;
        }
    }

    public void Close()
    {
        if (!IsBusy) Spec = null;
    }

    public async Task ConfirmAsync()
    {
        if (Spec is not { } spec) return;
        var name = Name.Trim();
        if (HasName && !spec.IsNameOptional && name.Length == 0)
        {
            Error = $"{spec.NameLabel} is required.";
            return;
        }

        if (spec.AsksCommand && string.IsNullOrWhiteSpace(Command))
        {
            Error = "Paste a curl command.";
            return;
        }

        await RunAsync(() => spec.Confirm(new ApikerDialogAnswer(name, Command.Trim(), Target?.Id)));
    }

    public async Task AlternativeAsync()
    {
        if (Spec?.Alternative is { } alternative) await RunAsync(alternative);
    }

    private async Task RunAsync(Func<Task<string?>> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            Error = await action() ?? "";
        }
        finally
        {
            IsBusy = false;
        }

        if (!HasError) Close();
    }
}
