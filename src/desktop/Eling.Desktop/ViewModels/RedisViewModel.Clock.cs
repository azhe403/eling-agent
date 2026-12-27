using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The one second clock: countdowns, the recheck of due keys and AutoRefresh.</summary>
public sealed partial class RedisViewModel
{
    private const int ProbeBatchSize = 200;

    private readonly HashSet<string> _probedSet = new(StringComparer.Ordinal);
    private DateTimeOffset _refreshedAtOffset;
    private bool _isAutoRefresh = true;
    private int _autoRefreshSeconds = 30;
    private bool _isDateTtl;
    private bool _isTicking;

    public bool IsAutoRefresh
    {
        get => _isAutoRefresh;
        set => this.RaiseAndSetIfChanged(ref _isAutoRefresh, value);
    }

    public IReadOnlyList<int> AutoRefreshChoices { get; } = [10, 15, 30, 60];

    public int AutoRefreshSeconds
    {
        get => _autoRefreshSeconds;
        set => this.RaiseAndSetIfChanged(ref _autoRefreshSeconds, value);
    }

    public IReadOnlyList<string> TtlModes { get; } = ["H:M:S", "Date"];

    public int TtlModeIndex
    {
        get => _isDateTtl ? 1 : 0;
        set
        {
            _isDateTtl = value == 1;
            this.RaisePropertyChanged();
            ShowClock();
        }
    }

    private bool IsDateTtl => _isDateTtl;

    public async Task TickAsync()
    {
        if (_connectionDto is null || _isTicking) return;
        _isTicking = true;
        try
        {
            ShowClock();
            var now = Now();
            if (_refreshedAtOffset == default) _refreshedAtOffset = now;
            if (IsAutoRefresh && now - _refreshedAtOffset >= TimeSpan.FromSeconds(AutoRefreshSeconds))
            {
                _refreshedAtOffset = now;
                await LoadPageAsync(_rootPrefix, refresh: true, silent: true);
            }

            await ProbeDueKeysAsync(now);
        }
        finally
        {
            _isTicking = false;
        }
    }

    private void ShowClock()
    {
        var now = Now();
        foreach (var row in Rows)
        {
            if (row.Leaf is not { } leaf) continue;
            var ttl = leaf.Expired ? "expired" : leaf.Gone ? "gone" : RedisText.Ttl(leaf.TtlSeconds, leaf.ExpiresAt, now, _isDateTtl);
            row.Detail = $"{leaf.Type} \u00b7 {ttl}";
        }

        this.RaisePropertyChanged(nameof(InspectMeta));
    }

    /// <summary>A countdown at zero means dead or rewritten; only the server knows which.</summary>
    private async Task ProbeDueKeysAsync(DateTimeOffset now)
    {
        if (_connectionDto is not { } connection) return;
        var due = _pageDictionary.Values
            .SelectMany(page => page.Keys)
            .Where(key => !key.Gone && key.ExpiresAt is { } at && at <= now && !_probedSet.Contains($"{key.Key}\n{at.Ticks}"))
            .DistinctBy(key => key.Key)
            .Take(ProbeBatchSize)
            .ToList();
        if (due.Count == 0) return;
        foreach (var key in due) _probedSet.Add($"{key.Key}\n{key.ExpiresAt!.Value.Ticks}");

        var generation = _treeGeneration;
        var result = await _apiClient.ProbeRedisKeysAsync(connection.Id, _database, [.. due.Select(key => key.Key)]);
        if (generation != _treeGeneration || !result.IsSuccess || result.Value is not { } answers) return;

        var answerDictionary = answers.ToDictionary(answer => answer.Key, StringComparer.Ordinal);
        var gonePrefixes = new List<string>();
        foreach (var entry in _pageDictionary.ToDictionary())
        {
            var prefix = entry.Key;
            var page = entry.Value;
            _pageDictionary[prefix] = page with { Keys = [.. page.Keys.Select(key => Apply(key, answerDictionary))] };
            if (page.Keys.Any(key => answerDictionary.TryGetValue(key.Key, out var answer) && !answer.Exists)) gonePrefixes.Add(prefix);
        }

        if (_inspectDto is { } inspected && answerDictionary.TryGetValue(inspected.Key, out var fresh))
        {
            _inspectDto = inspected with { TtlSeconds = fresh.Exists ? fresh.TtlSeconds : 0, ExpiresAt = fresh.ExpiresAt };
        }

        ShowRows();
        // The keyspace moved: read those pages again instead of waiting for AutoRefresh.
        foreach (var prefix in gonePrefixes) await LoadPageAsync(prefix, refresh: true, silent: true);
    }

    private static RedisKeyDto Apply(RedisKeyDto key, Dictionary<string, RedisProbeDto> answers) =>
        !answers.TryGetValue(key.Key, out var answer) ? key
        : answer.Exists ? key with { TtlSeconds = answer.TtlSeconds, ExpiresAt = answer.ExpiresAt, Gone = false, Expired = false }
        : key with { TtlSeconds = -1, ExpiresAt = null, Gone = true };
}
