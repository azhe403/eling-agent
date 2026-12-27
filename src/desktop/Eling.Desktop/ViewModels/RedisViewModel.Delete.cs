using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>Deleting one key, or every key under a previewed prefix.</summary>
public sealed partial class RedisViewModel
{
    private RedisDeleteTarget? _keyDeleteTarget;
    private RedisDeleteTarget? _prefixDeleteTarget;
    private RedisPrefixPreviewDto? _previewDto;
    private int _previewRequest;
    private bool _isDeleting;

    public ObservableCollection<string> PreviewKeys { get; } = [];

    public ControlMessage DeleteMessage { get; } = new();

    public bool IsKeyDeleteAsked => _keyDeleteTarget is not null;

    public string KeyToDelete => _keyDeleteTarget?.Name ?? "";

    public bool IsPrefixDeleteAsked => _prefixDeleteTarget is not null;

    public string PrefixToDelete => _prefixDeleteTarget?.Name ?? "";

    public bool IsPreviewLoading => IsPrefixDeleteAsked && _previewDto is null && !DeleteMessage.IsError;

    public string PreviewText => _previewDto is { } preview
        ? $"{preview.Total} {(preview.Total == 1 ? "key" : "keys")} under the following prefix will be permanently deleted."
        : "Counting the keys under the following prefix.";

    public string PreviewNote => _previewDto is { Truncated: true } preview
        ? $"Showing {preview.Keys.Count} of at least {preview.Total} \u2014 more keys will also be deleted."
        : "";

    public bool HasPreviewNote => PreviewNote.Length > 0;

    public bool IsDeleting
    {
        get => _isDeleting;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isDeleting, value);
            RaiseDelete();
        }
    }

    public bool CanDeleteKey => IsKeyDeleteAsked && !IsDeleting;

    public bool CanDeletePrefix => _previewDto is { Total: > 0 } && !IsDeleting;

    public void AskDeleteKey(string key)
    {
        if (_connectionDto is not { } connection || IsDeleting) return;
        CancelDelete();
        _keyDeleteTarget = new RedisDeleteTarget(connection.Id, _database, key);
        RaiseDelete();
    }

    public async Task AskDeletePrefixAsync(string prefix)
    {
        if (_connectionDto is not { } connection || IsDeleting || prefix.Length == 0) return;
        CancelDelete();
        var target = new RedisDeleteTarget(connection.Id, _database, prefix);
        _prefixDeleteTarget = target;
        var request = _previewRequest;
        RaiseDelete();
        var result = await _apiClient.PreviewRedisPrefixAsync(target.ConnectionId, target.Database, RedisText.EscapeGlob(prefix));
        if (request != _previewRequest) return;
        if (!result.IsSuccess || result.Value is not { } preview)
        {
            DeleteMessage.Error(result.Describe("Redis preview failed"));
        }
        else if (preview.Keys.Any(key => !key.StartsWith(prefix, StringComparison.Ordinal)))
        {
            DeleteMessage.Error("The server listed keys outside this prefix, so nothing can be deleted.");
        }
        else
        {
            _previewDto = preview;
            foreach (var key in preview.Keys) PreviewKeys.Add(key);
        }

        RaiseDelete();
    }

    public void CancelDelete()
    {
        _previewRequest++;
        _keyDeleteTarget = null;
        _prefixDeleteTarget = null;
        _previewDto = null;
        PreviewKeys.Clear();
        DeleteMessage.Clear();
        RaiseDelete();
    }

    public async Task ConfirmDeleteKeyAsync()
    {
        if (_keyDeleteTarget is not { } target || !CanDeleteKey || !IsCurrent(target)) return;
        IsDeleting = true;
        var result = await _apiClient.DeleteRedisKeyAsync(target.ConnectionId, target.Database, target.Name);
        IsDeleting = false;
        if (!ReferenceEquals(_keyDeleteTarget, target)) return;
        if (!result.IsSuccess)
        {
            DeleteMessage.Error(result.Describe("Redis delete failed"));
            RaiseDelete();
            return;
        }

        CancelDelete();
        if (_inspectKey == target.Name) CloseInspect();
        foreach (var entry in _pageDictionary.ToDictionary())
        {
            var prefix = entry.Key;
            var page = entry.Value;
            _pageDictionary[prefix] = page with { Keys = [.. page.Keys.Where(item => item.Key != target.Name)] };
        }

        await ReloadAfterDeleteAsync($"Redis key deleted: {target.Name}");
    }

    public async Task ConfirmDeletePrefixAsync()
    {
        if (_prefixDeleteTarget is not { } target || !CanDeletePrefix || !IsCurrent(target)) return;
        IsDeleting = true;
        var result = await _apiClient.DeleteRedisPrefixAsync(target.ConnectionId, target.Database, RedisText.EscapeGlob(target.Name));
        IsDeleting = false;
        if (!ReferenceEquals(_prefixDeleteTarget, target)) return;
        if (!result.IsSuccess || result.Value is not { } deleted)
        {
            DeleteMessage.Error(result.Describe("Redis delete failed"));
            RaiseDelete();
            return;
        }

        CancelDelete();
        var name = target.Name;
        if (_inspectKey.StartsWith(name, StringComparison.Ordinal)) CloseInspect();
        _expandedSet.RemoveWhere(prefix => prefix.StartsWith(name, StringComparison.Ordinal));
        foreach (var entry in _pageDictionary.ToDictionary())
        {
            var prefix = entry.Key;
            var page = entry.Value;
            if (prefix.StartsWith(name, StringComparison.Ordinal))
            {
                _pageDictionary.Remove(prefix);
                continue;
            }

            _pageDictionary[prefix] = page with
            {
                Nodes = [.. page.Nodes.Where(node => !node.Prefix.StartsWith(name, StringComparison.Ordinal))],
                Keys = [.. page.Keys.Where(item => !item.Key.StartsWith(name, StringComparison.Ordinal))]
            };
        }

        var more = deleted.Truncated ? " The server stopped early; more keys remain." : "";
        await ReloadAfterDeleteAsync($"{deleted.Deleted} {(deleted.Deleted == 1 ? "key" : "keys")} deleted under {name}.{more}");
    }

    private bool IsCurrent(RedisDeleteTarget target) => target.ConnectionId == _connectionDto?.Id && target.Database == _database;

    private async Task ReloadAfterDeleteAsync(string message)
    {
        ShowRows();
        var generation = _treeGeneration;
        await LoadPageAsync(_rootPrefix, refresh: true, silent: true);
        await LoadDatabasesAsync(refresh: true);
        if (generation == _treeGeneration) Message.Info(message);
    }

    private void RaiseDelete()
    {
        foreach (var name in new[]
        {
            nameof(IsKeyDeleteAsked), nameof(KeyToDelete), nameof(IsPrefixDeleteAsked), nameof(PrefixToDelete), nameof(IsPreviewLoading),
            nameof(PreviewText), nameof(PreviewNote), nameof(HasPreviewNote), nameof(CanDeleteKey), nameof(CanDeletePrefix)
        })
        {
            this.RaisePropertyChanged(name);
        }
    }
}
