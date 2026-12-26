using System.Runtime.InteropServices;
using CliWrap;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>System notifications per platform, with a fake bus and a fake runner. No test shows one.</summary>
public sealed class SystemNotificationTests
{
    private sealed class FakeBus : INotificationBus
    {
        public string[]? Capabilities { get; set; } = ["actions", "body", "body-markup"];
        public Exception? Failure { get; set; }
        public List<string[]> Sent { get; } = [];

        public event Action<uint, string>? ActionInvoked;

        public void Invoke(uint id, string action) => ActionInvoked?.Invoke(id, action);

        public Task<IReadOnlyList<string>> GetCapabilitiesAsync() => Capabilities is { } known
            ? Task.FromResult<IReadOnlyList<string>>(known)
            : throw new InvalidOperationException("no bus");

        public Task<uint> NotifyAsync(string title, string body, string[] actions)
        {
            if (Failure is not null) throw Failure;
            Sent.Add([title, body, .. actions]);
            return Task.FromResult((uint)(41 + Sent.Count));
        }
    }

    private static LinuxNotificationService CreateLinux(FakeBus bus) => new(bus, NullLogger<LinuxNotificationService>.Instance);

    [Fact]
    public void EachSystem_GetsItsOwnImplementation()
    {
        Assert.IsType<LinuxNotificationService>(SystemNotifications.Create(OSPlatform.Linux, NullLoggerFactory.Instance));
        Assert.IsType<MacNotificationService>(SystemNotifications.Create(OSPlatform.OSX, NullLoggerFactory.Instance));
        Assert.IsType<WindowsBalloonToastService>(SystemNotifications.Create(OSPlatform.Windows, NullLoggerFactory.Instance));
    }

    [Fact]
    public async Task Linux_IsSupported_OnceTheServiceAnswered()
    {
        var bus = new FakeBus { Capabilities = null };
        var service = CreateLinux(bus);
        Assert.False(service.IsSupported);

        await service.CheckAsync();
        Assert.False(service.IsSupported);
        Assert.Contains("No notification service", await service.ShowAsync("t", "m"));

        bus.Capabilities = [];
        await service.CheckAsync();
        Assert.True(service.IsSupported);
        Assert.Null(await service.ShowAsync("t", "m"));
        Assert.Equal(["t", "m"], bus.Sent.Single());
    }

    [Fact]
    public async Task Linux_ShowsTextAsText()
    {
        var bus = new FakeBus();
        var service = CreateLinux(bus);

        await service.ShowAsync("--help\u0007", "<a href=\"x\">$(id)</a> & more\nline");
        bus.Capabilities = ["body"];
        await service.CheckAsync();
        await service.ShowAsync("t", "a < b");

        Assert.Equal(["--help", "&lt;a href=\"x\"&gt;$(id)&lt;/a&gt; &amp; more\nline", "default", "Open Eling"], bus.Sent[0]);
        Assert.Equal(["t", "a < b"], bus.Sent[1]);
    }

    [Fact]
    public async Task Linux_AFailure_IsReturned()
    {
        var bus = new FakeBus { Failure = new InvalidOperationException("quota") };

        Assert.Contains("quota", await CreateLinux(bus).ShowAsync("t", "m"));
    }

    [Fact]
    public async Task Linux_OnlyAClickOnItsOwnNotification_Counts()
    {
        var bus = new FakeBus();
        var service = CreateLinux(bus);
        var clicks = 0;
        service.Clicked += () => clicks++;
        await service.ShowAsync("t", "m");

        bus.Invoke(7, "default");
        bus.Invoke(42, "other");
        Assert.Equal(0, clicks);
        bus.Invoke(42, "default");
        Assert.Equal(1, clicks);
    }

    [Fact]
    public async Task Mac_PassesTextAsArguments_BehindAFixedOne()
    {
        Command? started = null;
        var service = new MacNotificationService(NullLogger<MacNotificationService>.Instance, (command, _) =>
        {
            started = command;
            return Task.FromResult(0);
        });

        Assert.Null(await service.ShowAsync("-e", "\" & (do shell script \"id\") & \""));

        Assert.Equal("/usr/bin/osascript", started!.TargetFilePath);
        Assert.Equal(
            "-e \"on run argv\" -e \"display notification (item 3 of argv) with title (item 2 of argv)\" -e \"end run\" eling -e "
            + "\"\\\" & (do shell script \\\"id\\\") & \\\"\"",
            started.Arguments);
    }

    [Fact]
    public async Task Mac_AFailure_IsReturned()
    {
        var refused = new MacNotificationService(NullLogger<MacNotificationService>.Instance, (_, _) => Task.FromResult(1));
        var broken = new MacNotificationService(NullLogger<MacNotificationService>.Instance, (_, _) => throw new InvalidOperationException());

        Assert.Contains("exit code 1", await refused.ShowAsync("t", "m"));
        Assert.Contains("could not be sent", await broken.ShowAsync("t", "m"));
    }

    [Theory]
    [InlineData("short", "short")]
    [InlineData("  a\0b\tc\u001b ", "a b c")]
    [InlineData("12345678901", "123456789…")]
    [InlineData("12345678👩‍👩‍👧 x", "12345678…")]
    [InlineData(null, "")]
    public void Text_IsCleaned_AndCut(string? text, string expected)
    {
        var clean = SystemNotifications.Clean(text, 10);

        Assert.True(clean.Length <= 11);
        Assert.StartsWith(expected.TrimEnd('…'), clean);
        Assert.Equal(expected.EndsWith('…'), clean.EndsWith('…'));
    }

    [Fact]
    public void ABrokenCharacter_IsReplaced() =>
        Assert.Equal("a\ufffdb", SystemNotifications.Clean(new string(['a', '\ud800', 'b']), 10));
}
