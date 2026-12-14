using Eling.Backend.Apiker;
using Eling.Backend.Updates;
using Eling.Core.Apiker;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// The attention producers that ride existing background services: an available
/// update upserts one entry, a failing spec refresh upserts one error entry and
/// a recovery resolves it. The mapping is tested directly; the store's upsert
/// behavior is covered by JsonNotificationStoreTests.
/// </summary>
public sealed class AttentionNotificationProducerTests
{
    [Fact]
    public async Task UpdateAvailable_PublishesOneUpsertDraft()
    {
        var publisher = new RecordingPublisher();
        var status = new UpdateStatus
        {
            UpdateAvailable = true,
            LatestVersion = "2.0.0",
            CurrentVersion = "1.0.0",
        };

        await UpdateCheckerService.PublishUpdateAvailableAsync(
            publisher, NullLogger.Instance, status, CancellationToken.None);

        var draft = Assert.Single(publisher.Published);
        Assert.Equal("update_available", draft.DedupeKey);
        Assert.Equal("update_available", draft.TargetId);
        Assert.Equal(NotificationLevel.Info, draft.Level);
        Assert.Contains("2.0.0", draft.Message);
    }

    [Fact]
    public async Task ApikerRefreshFailure_PublishesErrorDraftKeyedBySpec()
    {
        var publisher = new RecordingPublisher();
        var spec = Spec();

        await ApikerImportScheduler.PublishRefreshOutcomeAsync(
            publisher, NullLogger.Instance, spec, new ApikerRefreshResult(null, "boom"), CancellationToken.None);

        var draft = Assert.Single(publisher.Published);
        Assert.Equal(NotificationLevel.Error, draft.Level);
        Assert.Equal("apiker_refresh:" + spec.Id, draft.DedupeKey);
        Assert.Contains("boom", draft.Message);
    }

    [Fact]
    public async Task ApikerRefreshSuccess_ResolvesTheEntry()
    {
        var publisher = new RecordingPublisher();
        var spec = Spec();

        await ApikerImportScheduler.PublishRefreshOutcomeAsync(
            publisher, NullLogger.Instance, spec, new ApikerRefreshResult(spec, null), CancellationToken.None);

        Assert.Empty(publisher.Published);
        var resolved = Assert.Single(publisher.Resolved);
        Assert.Equal("apiker_refresh:" + spec.Id, resolved.TargetId);
    }

    [Fact]
    public async Task NoPublisher_DoesNothing()
    {
        await UpdateCheckerService.PublishUpdateAvailableAsync(
            null, NullLogger.Instance, new UpdateStatus { UpdateAvailable = true }, CancellationToken.None);
        await ApikerImportScheduler.PublishRefreshOutcomeAsync(
            null, NullLogger.Instance, Spec(), new ApikerRefreshResult(null, "boom"), CancellationToken.None);
    }

    private static ApikerSpecSource Spec() => new(
        "spec-1", "mod-1", "url", "https://example.test/openapi.json", null, "payload",
        "Demo spec", "1.0", 3, true, 60, null, null, null, null,
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private sealed class RecordingPublisher : INotificationPublisher
    {
        public List<NotificationDraft> Published { get; } = [];

        public List<(string TargetId, string Message)> Resolved { get; } = [];

        public Task PublishAsync(NotificationDraft draft, CancellationToken ct = default)
        {
            Published.Add(draft);
            return Task.CompletedTask;
        }

        public Task ResolveAsync(string targetId, string message, CancellationToken ct = default)
        {
            Resolved.Add((targetId, message));
            return Task.CompletedTask;
        }
    }
}
