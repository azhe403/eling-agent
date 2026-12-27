using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The value inspector and the command runner.</summary>
public sealed partial class RedisViewModel
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    private RedisInspectDto? _inspectDto;
    private string _inspectKey = "";
    private int _inspectRequest;
    private string _commandText = "";
    private string _commandResult = "";
    private bool _isRunningCommand;

    public ObservableCollection<RedisEntryDto> Entries { get; } = [];

    public bool IsInspecting => _inspectDto is not null;

    public string InspectedKey => _inspectDto?.Key ?? "";

    public string InspectMeta => _inspectDto is { } dto
        ? $"{dto.Type} \u00b7 len {dto.Length} \u00b7 {RedisText.Ttl(dto.TtlSeconds, dto.ExpiresAt, Now(), IsDateTtl)}"
        : "";

    public string InspectSnapshot => _inspectDto is { } dto ? RedisText.CachedAsOf(dto.FromCache, dto.CachedAt) : "";

    public bool HasInspectSnapshot => InspectSnapshot.Length > 0;

    /// <summary>A plain value is shown in the code view; fields and members are listed.</summary>
    public bool IsSingleValue => _inspectDto?.Preview.Entries is [{ Field: null }];

    public bool IsEntryList => IsInspecting && !IsSingleValue && Entries.Count > 0;

    public bool HasNoEntries => IsInspecting && _inspectDto!.Preview.Entries.Count == 0;

    public bool IsPreviewTruncated => _inspectDto?.Preview.Truncated ?? false;

    public string ValueText => IsSingleValue ? Pretty(_inspectDto!.Preview.Entries[0].Value ?? "null") : "";

    public string ValueLanguage => ValueText.StartsWith('{') || ValueText.StartsWith('[') ? ".json" : ".txt";

    public string CommandText
    {
        get => _commandText;
        set => this.RaiseAndSetIfChanged(ref _commandText, value ?? "");
    }

    public string CommandResult
    {
        get => _commandResult;
        private set
        {
            this.RaiseAndSetIfChanged(ref _commandResult, value);
            this.RaisePropertyChanged(nameof(HasCommandResult));
        }
    }

    public bool HasCommandResult => _commandResult.Length > 0;

    public ControlMessage CommandMessage { get; } = new();

    public bool IsRunningCommand
    {
        get => _isRunningCommand;
        private set => this.RaiseAndSetIfChanged(ref _isRunningCommand, value);
    }

    public async Task InspectAsync(string key)
    {
        if (_connectionDto is not { } connection) return;
        var request = ++_inspectRequest;
        var database = _database;
        SelectKey(key);
        var result = await _apiClient.InspectRedisKeyAsync(connection.Id, database, key, refresh: false);
        if (request != _inspectRequest) return;
        if (!result.IsSuccess || result.Value is not { } value)
        {
            Message.Error(result.Describe("Redis inspect failed"));
            CloseInspect();
            return;
        }

        ShowInspect(value);
        if (!value.FromCache) return;
        var fresh = await _apiClient.InspectRedisKeyAsync(connection.Id, database, key, refresh: true);
        // When the server cannot answer, the snapshot stays and says it is one.
        if (request == _inspectRequest && fresh.IsSuccess && fresh.Value is { } live) ShowInspect(live);
    }

    public void CloseInspect()
    {
        _inspectRequest++;
        SelectKey("");
        ShowInspect(null);
    }

    public async Task RunCommandAsync()
    {
        if (_connectionDto is not { } connection || IsRunningCommand) return;
        var parts = RedisText.SplitCommand(CommandText);
        if (parts.Count == 0) return;
        var generation = _treeGeneration;
        IsRunningCommand = true;
        var result = await _apiClient.RunRedisCommandAsync(connection.Id, _database, parts[0], [.. parts.Skip(1)]);
        IsRunningCommand = false;
        if (generation != _treeGeneration) return;
        if (!result.IsSuccess || result.Value is not { } answer)
        {
            CommandResult = "";
            CommandMessage.Error(result.Describe("The command failed"));
            return;
        }

        CommandMessage.Info($"Result: {answer.Kind}");
        CommandResult = answer.Value is { } element
            ? element.ValueKind == JsonValueKind.String ? Pretty(element.GetString() ?? "") : JsonSerializer.Serialize(element, IndentedJsonOptions)
            : "(nil)";
    }

    private void SelectKey(string key)
    {
        _inspectKey = key;
        foreach (var row in Rows) row.IsSelected = row.IsKey && row.Path == key;
    }

    private void ShowInspect(RedisInspectDto? value)
    {
        _inspectDto = value;
        Entries.Clear();
        foreach (var entry in value?.Preview.Entries ?? []) Entries.Add(entry);
        foreach (var name in new[]
        {
            nameof(IsInspecting), nameof(InspectedKey), nameof(InspectMeta), nameof(InspectSnapshot), nameof(HasInspectSnapshot),
            nameof(IsSingleValue), nameof(IsEntryList), nameof(HasNoEntries), nameof(IsPreviewTruncated), nameof(ValueText), nameof(ValueLanguage)
        })
        {
            this.RaisePropertyChanged(name);
        }
    }

    private string Pretty(string text)
    {
        var trimmed = text.TrimStart();
        if (!trimmed.StartsWith('{') && !trimmed.StartsWith('[')) return text;
        try
        {
            using var document = JsonDocument.Parse(text);
            return JsonSerializer.Serialize(document.RootElement, IndentedJsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogDebug("A Redis value looks like JSON but is not: {Error}", ex.GetType().Name);
            return text;
        }
    }
}
