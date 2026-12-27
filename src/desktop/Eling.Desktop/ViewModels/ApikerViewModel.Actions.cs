using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>What the menus of the tree do.</summary>
public partial class ApikerViewModel
{
    /// <summary>The backend refuses a module below this level; a root module is level 1.</summary>
    private const int MaxModuleDepth = 10;

    private string? _newEndpointModuleId;

    public ApikerDialogViewModel Dialog { get; } = new();

    /// <summary>The module a new endpoint goes to; not always the selected one.</summary>
    private string? NewEndpointModuleId
    {
        get => _newEndpointModuleId;
        set
        {
            _newEndpointModuleId = value;
            this.RaisePropertyChanged(nameof(NewEndpointWarning));
            this.RaisePropertyChanged(nameof(HasNewEndpointWarning));
        }
    }

    public void AskNewModule() => AskNewModule(null);

    public void AskImportCurl() => AskImportCurl(null, "");

    public void AskNewPlaygroundFolder() => AskNewFolder("");

    public void OpenModuleSettings(ApikerTreeRow row) => ActivateTab(OpenModuleTab(row));

    /// <summary>The Delete button of the module settings.</summary>
    public void AskDeleteSelectedModule()
    {
        if (_module is { } module && FindModule(module.Id) is { } row) AskDeleteModule(row);
    }

    private ApikerTreeRow WithMenu(ApikerTreeRow row)
    {
        row.MenuSource = BuildMenu;
        return row;
    }

    private List<ApikerMenuItem> BuildMenu(ApikerTreeRow row) => row.Kind switch
    {
        ApikerRowKind.Playground =>
        [
            new("New folder", () => AskNewFolder(""), ApikerIcons.NewFolder),
            new("Import curl", () => AskImportCurl(null, ""), ApikerIcons.Curl)
        ],
        ApikerRowKind.Folder when row.ModuleId.Length == 0 => [new("New folder", () => AskNewFolder($"{row.FolderPath}/"), ApikerIcons.NewFolder)],
        ApikerRowKind.Folder =>
        [
            new("New endpoint", () => OpenNewEndpoint(row.ModuleId, row.FolderPath), ApikerIcons.Plus),
            new("Import curl", () => AskImportCurl(row.ModuleId, row.FolderPath), ApikerIcons.Curl)
        ],
        ApikerRowKind.Module => BuildModuleMenu(row),
        _ => BuildRequestMenu(row, row.Request!)
    };

    private List<ApikerMenuItem> BuildModuleMenu(ApikerTreeRow row)
    {
        List<ApikerMenuItem> menu = [];
        if (row.Depth + 2 <= MaxModuleDepth) menu.Add(new("New module", () => AskNewModule(row.Id), ApikerIcons.NewFolder));
        menu.Add(new("New endpoint", () => OpenNewEndpoint(row.Id, ""), ApikerIcons.Plus));
        menu.Add(new("Import curl", () => AskImportCurl(row.Id, ""), ApikerIcons.Curl));
        menu.Add(new("Module settings", () => OpenModuleSettings(row), ApikerIcons.Settings));
        return menu;
    }

    private List<ApikerMenuItem> BuildRequestMenu(ApikerTreeRow row, ApikerRequestRow request)
    {
        List<ApikerMenuItem> menu = [];
        if (!request.IsPlayground) menu.Add(new("Rename", () => AskRename(request), ApikerIcons.Rename));
        menu.Add(new("Duplicate", () =>
        {
            if (request.IsTracked) SelectedTreeRow = row;
            Duplicate(request);
        }, ApikerIcons.Duplicate));
        if (request.IsPlayground) menu.Add(new("Move to folder", () => AskMove(request), ApikerIcons.NewFolder));
        if (request.IsTracked)
        {
            menu.Add(new("Detach from source", () => AskDetach(request), ApikerIcons.Detach));
            menu.Add(new("Revert to spec", () => AskRevert(request), ApikerIcons.Revert));
        }

        menu.Add(new("Delete", () => AskDelete(request), ApikerIcons.Delete));
        return menu;
    }

    private void AskNewModule(string? parentId) => Dialog.Open(new ApikerDialogSpec
    {
        Title = "New module",
        Message = "A new module is a root unless you choose a parent.",
        NameLabel = "Name",
        TargetLabel = "Parent",
        Targets = ModuleOptions("Root", MaxModuleDepth - 1),
        TargetId = parentId,
        ConfirmText = "Add",
        Confirm = answer =>
        {
            if (answer.TargetId is { } parent) ShowFolder(parent, null);
            return FinishAsync(_apiClient.CreateApikerModuleAsync(answer.Name, answer.TargetId), $"Added {answer.Name}.");
        }
    });

    private void AskNewFolder(string start) => Dialog.Open(new ApikerDialogSpec
    {
        Title = "New Playground folder",
        Message = "A path such as a/b makes a folder inside another one.",
        NameLabel = "Folder",
        Name = start,
        ConfirmText = "Add",
        Confirm = answer =>
        {
            ShowFolder("", answer.Name);
            return FinishAsync(_apiClient.CreateApikerPlaygroundFolderAsync(answer.Name), $"Added {answer.Name}.");
        }
    });

    private void AskImportCurl(string? moduleId, string folder) => Dialog.Open(new ApikerDialogSpec
    {
        Title = "Import curl",
        Message = folder.Length == 0
            ? "Save the command to the Playground, or to a module as a manual request."
            : $"Saved in the folder {folder}. Choosing another place saves it at the top there.",
        NameLabel = "Name",
        AsksCommand = true,
        TargetLabel = "Save to",
        Targets = ModuleOptions("Playground", MaxModuleDepth),
        TargetId = moduleId,
        WarningFor = target => target is not null && HasAnySource(target)
            ? "This module is linked to an OpenAPI source. A manual request is not part of that document, so a reimport can leave it out of sync or remove it."
            : "",
        ConfirmText = "Import",
        Confirm = answer =>
        {
            var targetFolder = answer.TargetId == moduleId && folder.Length > 0 ? folder : null;
            ShowFolder(answer.TargetId ?? "", targetFolder);
            return FinishAsync(_apiClient.ImportApikerCurlAsync(answer.TargetId, targetFolder, answer.Name, answer.Command), $"Imported {answer.Name}.");
        }
    });

    private void AskDeleteModule(ApikerTreeRow row)
    {
        var ids = ApikerTreeRow.Flatten([row.Node!]).Select(module => module.Id).ToList();
        var requests = ids.Sum(id => _moduleDetails.GetValueOrDefault(id)?.Requests.Count ?? 0);
        Dialog.Open(new ApikerDialogSpec
        {
            Title = $"Delete the module {row.Name}?",
            Message = DeleteModuleText(ids.Count - 1, requests),
            ConfirmText = "Delete module",
            IsDanger = true,
            Confirm = _ => FinishAsync(_apiClient.DeleteApikerModuleAsync(row.Id), $"Deleted {row.Name}.")
        });
    }

    private static string DeleteModuleText(int modules, int requests)
    {
        var parts = new List<string>();
        if (modules > 0) parts.Add($"{Counted(modules, "module")} below it");
        if (requests > 0) parts.Add(Counted(requests, "request"));
        return parts.Count == 0
            ? "Its environments and sources are deleted too. It cannot be undone."
            : $"This also deletes {string.Join(" and ", parts)}, with their environments and sources. It cannot be undone.";
    }

    private void AskRename(ApikerRequestRow request) => Dialog.Open(new ApikerDialogSpec
    {
        Title = "Rename request",
        Message = "The request keeps its method, path and saved inputs. A request from a spec gets the spec's name back on the next reimport.",
        NameLabel = "Name",
        Name = request.Name,
        ConfirmText = "Rename",
        Confirm = answer => FinishAsync(_apiClient.RenameApikerRequestAsync(request.Id, answer.Name), "Request renamed.")
    });

    private void AskMove(ApikerRequestRow request) => Dialog.Open(new ApikerDialogSpec
    {
        Title = $"Move {request.Name}",
        Message = "Leave the folder empty for the top of the Playground.",
        NameLabel = "Folder",
        Name = request.Request.Folder ?? "",
        IsNameOptional = true,
        ConfirmText = "Move",
        Confirm = answer =>
        {
            ShowFolder("", answer.Name);
            return FinishAsync(_apiClient.MoveApikerPlaygroundEntryAsync(request.Id, ApikerFolderNode.CleanPath(answer.Name)), $"Moved {request.Name}.");
        }
    });

    /// <summary>A copy of a request that follows a URL source no longer follows it, so a preset is offered instead.</summary>
    private void Duplicate(ApikerRequestRow request)
    {
        if (!request.IsTracked)
        {
            _ = DuplicateNowAsync(request);
            return;
        }

        Dialog.Open(new ApikerDialogSpec
        {
            Title = $"Duplicate {request.Name}?",
            Message = "Create preset (recommended): saves the current inputs below this request, which stays in sync with the spec.\n\nDuplicate: makes a separate manual request that no reimport updates.",
            NameLabel = "Preset name",
            ConfirmText = "Create preset",
            Confirm = async answer =>
            {
                if (await _apiClient.CreateApikerPresetAsync(request.Id, answer.Name, CaptureInputs().ToJson(SelectedPreset?.Preset.Inputs)) is null) return "The preset was not saved.";
                if (SelectedRequest?.Id == request.Id) await LoadPresetsAsync(request.Id);
                SetStatus($"Saved the preset {answer.Name}.", false);
                return null;
            },
            AlternativeText = "Duplicate",
            Alternative = () => FinishAsync(_apiClient.DuplicateApikerRequestAsync(request.Id, false), $"Duplicated {request.Name}.")
        });
    }

    private async Task DuplicateNowAsync(ApikerRequestRow request)
    {
        var error = await FinishAsync(_apiClient.DuplicateApikerRequestAsync(request.Id, request.IsPlayground), $"Duplicated {request.Name}.");
        if (error is not null) SetStatus(error, true);
    }

    private void AskDetach(ApikerRequestRow request) => Dialog.Open(new ApikerDialogSpec
    {
        Title = $"Detach {request.Name}?",
        Message = "It becomes a manual request: you can edit its path, and reimports no longer update it.",
        ConfirmText = "Detach",
        Confirm = _ => FinishAsync(_apiClient.DetachApikerRequestAsync(request.Id), $"Detached {request.Name}.")
    });

    private void AskRevert(ApikerRequestRow request) => Dialog.Open(new ApikerDialogSpec
    {
        Title = $"Revert {request.Name}?",
        Message = "Its method, path and body go back to what the source last declared.",
        ConfirmText = "Revert",
        Confirm = async _ =>
        {
            var error = await FinishAsync(_apiClient.RevertApikerRequestAsync(request.Id), $"Reverted {request.Name}.");
            if (error is null) ResetTabInputs(request.Id);
            return error;
        }
    });

    private void AskDelete(ApikerRequestRow request) => Dialog.Open(new ApikerDialogSpec
    {
        Title = $"Delete {request.Name}?",
        Message = request.IsManual
            ? "Its saved presets are deleted too."
            : "Its saved presets are deleted too. A request generated from a spec comes back on the next reimport, without them.",
        ConfirmText = "Delete",
        IsDanger = true,
        Confirm = _ => FinishAsync(_apiClient.DeleteApikerRequestAsync(request.Id, request.IsPlayground), $"Deleted {request.Name}.")
    });

    /// <summary>Reads the page again after a change. The answer is why the change failed, if it did.</summary>
    private async Task<string?> FinishAsync<T>(Task<ApiResult<T>> change, string done)
    {
        var result = await change;
        if (result.Failure != ApiFailure.None) return result.Error ?? "Eling on this instance could not do this.";
        await LoadAsync();
        SetStatus(done, false);
        return null;
    }

    /// <summary>The modules to choose from, indented, below an entry for none of them.</summary>
    private List<ApikerParentOption> ModuleOptions(string none, int maxLevel) =>
    [
        new(null, none),
        .. ApikerTreeRow.Flatten(_moduleTree)
            .Where(row => row.Depth < maxLevel)
            .Select(row => new ApikerParentOption(row.Id, new string(' ', row.Depth * 2) + row.Name))
    ];

    private static string Counted(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
