using System.Text.Json;
using Eling.Core.Approval;
using Eling.Core.Database;
using Eling.Core.Serialization;

namespace Eling.Core.Tests;

public sealed class ToolApprovalModelsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Settings_Default_Is_50_And_Out_Of_Range_Is_Refused()
    {
        // Arrange & Act
        var created = ToolApprovalSettings.TryCreate(ToolApprovalSettings.Default, out var settings, out var refusal);

        // Assert
        Assert.Equal(50, ToolApprovalSettings.Default);
        Assert.True(created);
        Assert.Equal(50, settings.WaitSeconds);
        Assert.Null(refusal);

        Assert.False(ToolApprovalSettings.TryCreate(9, out _, out var tooLow));
        Assert.NotNull(tooLow);
        Assert.Contains("10-300", tooLow);

        Assert.False(ToolApprovalSettings.TryCreate(301, out _, out var tooHigh));
        Assert.NotNull(tooHigh);

        // Both bounds are accepted.
        Assert.True(ToolApprovalSettings.TryCreate(10, out _, out _));
        Assert.True(ToolApprovalSettings.TryCreate(300, out _, out _));
    }

    [Fact]
    public void Grant_Covers_Only_Named_Unexpired_Operations()
    {
        // Arrange
        var grant = new ToolApprovalGrant(
            "conn-1",
            ["redis.set"],
            T0.AddMinutes(10),
            T0);

        // Assert
        Assert.True(grant.Covers("redis.set", T0));
        Assert.False(grant.Covers("redis.delete", T0));
        Assert.False(grant.Covers("redis.set", T0.AddMinutes(10)));
        Assert.False(grant.Covers("redis.set", T0.AddMinutes(11)));
        Assert.False(grant.Covers("", T0));
    }

    [Fact]
    public void Request_RoundTrips_As_Json()
    {
        // Arrange - the payload carries a 1 KB preview, the largest a requester may supply.
        var preview = new string('v', 1024);
        var request = new ToolApprovalRequest(
            Id: "01request",
            Kind: ToolApprovalKind.Redis,
            Operation: "redis.set",
            ConnectionId: "conn-1",
            ConnectionName: "Local cache",
            Environment: DatabaseEnvironment.Development,
            Reason: "clear a stale key",
            Payload: preview,
            Status: ToolApprovalStatus.Pending,
            CreatedAt: T0,
            HeartbeatAt: T0,
            DecidedAt: null,
            Approval: null);

        // Act
        var json = JsonSerializer.Serialize(request, JsonDefaults.Shared);

        // Assert - camelCase on the wire, and every field survives the trip.
        Assert.Contains("\"connectionName\"", json);
        Assert.Contains("\"heartbeatAt\"", json);
        Assert.Contains("\"decidedAt\"", json);

        var back = JsonSerializer.Deserialize<ToolApprovalRequest>(json, JsonDefaults.Shared);
        Assert.Equal(request, back);
        Assert.Equal(1024, back!.Payload.Length);
    }

    [Fact]
    public void Status_And_Kind_Constants_Are_The_Wire_Spellings()
    {
        // The shared file and the dashboard read these strings verbatim, so a
        // rename is a wire change, not a refactor.
        var statuses = new[]
        {
            ToolApprovalStatus.Pending,
            ToolApprovalStatus.Approved,
            ToolApprovalStatus.Executing,
            ToolApprovalStatus.Done,
            ToolApprovalStatus.Denied,
            ToolApprovalStatus.Expired,
        };

        Assert.Equal(["pending", "approved", "executing", "done", "denied", "expired"], statuses);
        Assert.Equal("sql", ToolApprovalKind.Sql);
        Assert.Equal("redis", ToolApprovalKind.Redis);
    }

    [Fact]
    public void Outcome_Defaults()
    {
        // An approval is manual and not expired unless the caller says otherwise.
        var approved = new ToolApprovalOutcome(true);

        Assert.True(approved.Approved);
        Assert.False(approved.Auto);
        Assert.False(approved.Expired);
        Assert.Equal("", approved.Message);

        var auto = new ToolApprovalOutcome(true, Auto: true);
        Assert.True(auto.Auto);
    }
}
