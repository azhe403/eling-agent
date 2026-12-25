#:include ../lib/McpSubscription.cs
#:include ../lib/McpClientSession.cs

using DevRelay;

// Regression harness for what the relay remembers about its client. A client on
// MCP 2026-07-28 never sends initialize; waiting for one kept the old backend
// running forever after a rebuild. Run with:
//   dotnet run --file scripts/tests/mcp-client-session.test.cs

const string Initialize = """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{}}""";
const string Discover = """{"jsonrpc":"2.0","id":0,"method":"server/discover","params":{}}""";
const string Reply = """{"jsonrpc":"2.0","id":0,"result":{}}""";
const string Listen = """{"jsonrpc":"2.0","id":"s1","method":"subscriptions/listen","params":{"notifications":{"toolsListChanged":true}}}""";
const string Acknowledged = """{"jsonrpc":"2.0","method":"notifications/subscriptions/acknowledged","params":{"_meta":{"io.modelcontextprotocol/subscriptionId":"s1"}}}""";
const string Changed = """{"jsonrpc":"2.0","method":"notifications/tools/list_changed","params":{"_meta":{"io.modelcontextprotocol/subscriptionId":"s1"}}}""";

var failures = 0;

void Check(string name, bool passed)
{
    if (passed)
    {
        Console.WriteLine($"PASS {name}");
        return;
    }

    failures++;
    Console.Error.WriteLine($"FAIL {name}");
}

var modern = new McpClientSession();
modern.OnClientLine(Discover);
Check("a client is not connected before its first reply", !modern.Connected.IsCompleted);
modern.OnBackendLine("""{"jsonrpc":"2.0","method":"notifications/message"}""", 0);
Check("a notification does not count as a reply", !modern.Connected.IsCompleted);
Check("a reply is forwarded", modern.OnBackendLine(Reply, 0) == Reply);
Check("a client without initialize connects on its first reply", modern.Connected.IsCompleted);
Check("a client without initialize has nothing to replay", modern.InitializeLine is null && !modern.InitializeAnswered);

var legacy = new McpClientSession();
legacy.OnClientLine(Initialize);
Check("initialize is kept for a replay", legacy.InitializeLine == Initialize && !legacy.InitializeAnswered);
legacy.OnBackendLine(Reply, 0);
Check("the initialize reply connects the client", legacy.InitializeAnswered && legacy.Connected.IsCompleted);

var fallback = new McpClientSession();
fallback.OnClientLine(Discover);
fallback.OnBackendLine(Reply, 0);
fallback.OnClientLine(Initialize.Replace("\"id\":0", "\"id\":1"));
Check("a discover reply does not answer a later initialize", !fallback.InitializeAnswered);

var quoted = new McpClientSession();
quoted.OnClientLine("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"arguments":{"method":"initialize"}}}""");
Check("a tool argument is not mistaken for initialize", quoted.InitializeLine is null);

var subscribed = new McpClientSession();
subscribed.OnClientLine(Listen);
Check("the first acknowledgement is forwarded", subscribed.OnBackendLine(Acknowledged, 0) == Acknowledged);
Check("an open subscription is sent again", subscribed.ReopenSubscriptions() is [Listen]);
Check("a repeated acknowledgement becomes a tool list change", subscribed.OnBackendLine(Acknowledged, 0) == Changed);

var early = new McpClientSession();
early.OnClientLine(Listen);
early.ReopenSubscriptions();
Check("an acknowledgement the client never got is forwarded", early.OnBackendLine(Acknowledged, 0) == Acknowledged);

var replacedTwice = new McpClientSession();
replacedTwice.OnClientLine(Listen);
replacedTwice.OnBackendLine(Acknowledged, 0);
var second = replacedTwice.BeginBackend();
replacedTwice.ReopenSubscriptions();
var third = replacedTwice.BeginBackend();
replacedTwice.ReopenSubscriptions();
Check("a late acknowledgement of a replaced backend is dropped", replacedTwice.OnBackendLine(Acknowledged, second) is null);
Check("the current backend still announces its tools", replacedTwice.OnBackendLine(Acknowledged, third) == Changed);

var quiet = new McpClientSession();
quiet.OnClientLine(Listen.Replace("true", "false"));
quiet.OnBackendLine(Acknowledged, 0);
quiet.ReopenSubscriptions();
Check("a client that did not ask for tool changes gets none", quiet.OnBackendLine(Acknowledged, 0) is null);

var numeric = new McpClientSession();
numeric.OnClientLine(Listen.Replace("\"s1\"", "1"));
numeric.OnClientLine("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"1"}}""");
Check("the id 1 is not the id \"1\"", numeric.ReopenSubscriptions().Count == 1);

var cancelled = new McpClientSession();
cancelled.OnClientLine(Listen);
cancelled.OnClientLine("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"s1"}}""");
Check("a cancelled subscription is not sent again", cancelled.ReopenSubscriptions().Count == 0);

var closed = new McpClientSession();
closed.OnClientLine(Listen);
closed.OnBackendLine("""{"jsonrpc":"2.0","id":"s1","result":{}}""", 0);
Check("a subscription the backend closed is not sent again", closed.ReopenSubscriptions().Count == 0);

var noise = new McpClientSession();
noise.OnClientLine("not json");
Check("a line that is not JSON passes through", noise.OnBackendLine("not json", 0) == "not json");

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} client session check(s) failed");
    return 1;
}

Console.WriteLine("client session: all checks passed");
return 0;
