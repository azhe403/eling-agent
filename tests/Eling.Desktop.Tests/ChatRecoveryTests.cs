using System.Net;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Runtime.InteropServices;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Tests;

/// <summary>Retry, reloading history, and what stays true while a turn is still running.</summary>
public class ChatRecoveryTests
{
    private const string OneChat = """[{"id":"c1","workspace":"/work/a","title":"Old","updatedAt":"2026-12-24T00:00:00+00:00"}]""";
    private const string StoredMessages = """[{"role":"User","text":"old question"},{"role":"Assistant","text":"old answer"}]""";

    private readonly ChatTestBackend _backend = new();

    private async Task<ChatViewModel> OpenAsync()
    {
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();
        return vm;
    }

    private Task Send(ChatViewModel vm, string text)
    {
        var send = Task.CompletedTask;
        _backend.Click(() =>
        {
            vm.Input = text;
            send = vm.SendCommand.Execute().FirstAsync().ToTask();
        });
        return send;
    }

    private static Task Run(ReactiveUI.Reactive.ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> command) =>
        command.Execute().FirstAsync().ToTask();

    private static IEnumerable<string> Texts(ChatViewModel vm) => vm.Messages.Select(row => row.Text);

    [Fact]
    public async Task FoldersThatDifferOnlyInCase_AreSeparate_WhereTheFileSystemSaysSo()
    {
        _backend.RootB = "/work/A";
        var vm = await OpenAsync();
        _backend.Click(() => vm.SwitchToWorkspace("/work/a"));
        var inLower = vm.Messages;

        _backend.Click(() => vm.SwitchToWorkspace("/work/A"));

        var ignoresCase = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
        Assert.Equal(ignoresCase, ReferenceEquals(inLower, vm.Messages));
    }

    [Theory]
    [InlineData(2, false, false)]
    [InlineData(2, false, true)]
    [InlineData(ChatSession.PageSize + 5, true, false)]
    public async Task Retry_KeepsTheToolsThatRan_AndNeverRepeatsTheMessage(int tools, bool fold, bool speaksFirst)
    {
        var vm = await OpenAsync();
        var send = Send(vm, "clean up");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1");
        if (speaksFirst)
        {
            await stream.DeltaAsync("I will delete them.");
        }

        for (var i = 0; i < tools; i++)
        {
            await stream.ToolAsync($"t{i}", "file_delete", """{"path":"a.cs"}""");
            await stream.ToolResultAsync($"t{i}", "file_delete", "deleted");
        }

        stream.Close();
        await send;
        if (fold)
        {
            _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceB));
            _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceA));
            Assert.DoesNotContain(vm.Messages, row => row.IsUser);
        }

        var retry = Run(vm.RetryCommand);
        await (await _backend.StreamAsync(1)).DoneAsync("c1", "finished");
        await retry;
        Assert.Equal([false, true], _backend.StreamRequests.Select(request => request.GetProperty("retry").GetBoolean()));

        vm.ShowEarlier();
        Assert.Equal("clean up", Assert.Single(vm.Messages, row => row.IsUser).Text);
        Assert.Equal(tools, vm.Messages.OfType<ChatToolRow>().Count(row => row.State == ToolRunState.Done));
        Assert.Equal("finished", vm.Messages[^1].Text);
        Assert.Equal("clean up", _backend.StreamRequests.Last().GetProperty("message").GetString());
    }

    [Fact]
    public async Task AutoWarning_StaysUntilTheAutoTurnEnds_AfterSelectingAsk()
    {
        var vm = await OpenAsync();
        await Run(vm.AutoApprovalCommand);
        var send = Send(vm, "go");
        var stream = await _backend.StreamAsync(0);

        await Run(vm.AskApprovalCommand);

        Assert.False(vm.IsAutoApproval);
        Assert.True(vm.ShowAutoWarning);
        Assert.Contains("until this turn ends", vm.AutoWarningText);

        await stream.DoneAsync("c1", "ok");
        await send;
        Assert.False(vm.ShowAutoWarning);
    }

    [Fact]
    public async Task SendingBeforeHistoryLoaded_KeepsBoth_AndSendsAfterTheHistory()
    {
        var gate = new TaskCompletionSource();
        _backend.ChatsInA = OneChat;
        _backend.History = StoredMessages;
        _backend.HistoryGate = gate.Task;
        var vm = await OpenAsync();
        vm.SelectedRow = vm.SidebarItems.Single(row => row.ChatId == "c1");

        var send = Send(vm, "new question");
        Assert.Equal(["new question"], Texts(vm));
        await Task.Delay(100);
        Assert.Empty(_backend.StreamRequests);

        gate.SetResult();
        await (await _backend.StreamAsync(0)).DoneAsync("c1", "new answer");
        await send;

        Assert.Equal(["old question", "old answer", "new question", "new answer"], Texts(vm));
    }

    [Fact]
    public async Task FailedHistoryLoad_CanBeTriedAgain_WithoutRepeatingWhatWasSentMeanwhile()
    {
        _backend.ChatsInA = OneChat;
        _backend.HistoryStatus = HttpStatusCode.InternalServerError;
        var vm = await OpenAsync();
        vm.SelectedRow = vm.SidebarItems.Single(row => row.ChatId == "c1");
        await _backend.WaitAsync(() => vm.CanReloadHistory);
        Assert.Contains("Load failed", vm.StatusText);

        var send = Send(vm, "new question");
        await (await _backend.StreamAsync(0)).DoneAsync("c1", "new answer");
        await send;

        _backend.HistoryStatus = HttpStatusCode.OK;
        _backend.History = StoredMessages[..^1]
            + """,{"role":"User","text":"new question"},{"role":"Assistant","text":"new answer"}]""";
        vm.ReloadHistory();
        await _backend.WaitAsync(() => vm.Messages.Count == 4);

        Assert.False(vm.CanReloadHistory);
        Assert.Equal(["old question", "old answer", "new question", "new answer"], Texts(vm));
    }

    [Fact]
    public async Task FailedHistoryLoad_IsTriedAgain_WhenTheChatIsReopened()
    {
        _backend.ChatsInA = OneChat;
        _backend.History = StoredMessages;
        _backend.HistoryStatus = HttpStatusCode.InternalServerError;
        var vm = await OpenAsync();
        vm.SelectedRow = vm.SidebarItems.Single(row => row.ChatId == "c1");
        await _backend.WaitAsync(() => vm.CanReloadHistory);

        _backend.HistoryStatus = HttpStatusCode.OK;
        _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceB));
        _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceA));

        await _backend.WaitAsync(() => vm.Messages.Count == 2);
        Assert.Equal("", vm.StatusText);
    }
}
