namespace Eling.Backend.Tests;

/// <summary>
/// A program named claude that speaks the protocol of the real one: it reads its options and its input
/// like it, and asks for permission with real HTTP requests. Each run leaves what it got in a folder.
/// </summary>
internal sealed class AgentClaudeStub
{
    // Needs only a POSIX shell and curl. The scenario of the test is sourced and prints the output.
    private const string Program = """
        #!/bin/sh
        dir=$(dirname "$0")
        n=0
        until mkdir "$dir/run-$n" 2>/dev/null; do n=$((n+1)); done
        run="$dir/run-$n"
        for arg in "$@"; do printf '%s\n' "$arg"; done > "$run/args"
        env > "$run/env"
        pwd > "$run/cwd"
        session=
        while [ $# -gt 0 ]; do
          case "$1" in
            --mcp-config) config="$2"; ls -ld "$(dirname "$2")" "$2" > "$run/modes"; cp "$2" "$run/config" ;;
            --append-system-prompt-file) cp "$2" "$run/system-prompt" ;;
            --resume) session="$2" ;;
          esac
          shift
        done
        message=$(cat)
        printf '%s' "$message" > "$run/message"
        url=$(sed -n 's/.*"url":"\([^"]*\)".*/\1/p' "$config")
        secret=$(sed -n 's/.*"Bearer \([^"]*\)".*/\1/p' "$config")
        printf '%s' "$secret" > "$run/secret"

        emit() { printf '%s\n' "$1"; }
        init() { emit '{"type":"system","subtype":"init","session_id":"'"$1"'","tools":["Bash"]}'; }
        begin() { emit '{"type":"stream_event","parent_tool_use_id":null,"event":{"type":"message_start"}}'; }
        # The text arrives as deltas and again as a whole, like from the real program.
        say() {
          begin
          emit '{"type":"stream_event","parent_tool_use_id":null,"event":{"type":"content_block_start","content_block":{"type":"text","text":""}}}'
          for part in "$@"; do
            emit '{"type":"stream_event","parent_tool_use_id":null,"event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"'"$part"'"}}}'
          done
          whole=$(printf '%s' "$@")
          emit '{"type":"assistant","parent_tool_use_id":null,"message":{"model":"m","content":[{"type":"text","text":"'"$whole"'"}]}}'
        }
        tool() { emit '{"type":"assistant","parent_tool_use_id":null,"message":{"model":"m","content":[{"type":"tool_use","id":"'"$1"'","name":"'"$2"'","input":'"$3"'}]}}'; }
        answer() { emit '{"type":"user","parent_tool_use_id":null,"message":{"content":[{"type":"tool_result","tool_use_id":"'"$1"'","content":"'"$2"'","is_error":'"${3:-false}"'}]}}'; }
        finish() { emit '{"type":"result","subtype":"success","is_error":false,"result":"'"$1"'","session_id":"s"}'; }
        # Prints the answer of the permission tool: id, tool, input and, for tests, another secret.
        ask() {
          curl -sN --noproxy '*' -H "Authorization: Bearer ${4:-$secret}" -H 'Content-Type: application/json' \
            -H 'Accept: application/json, text/event-stream' \
            -d '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"approve","arguments":{"tool_name":"'"$2"'","tool_use_id":"'"$1"'","input":'"$3"'}}}' \
            "$url" > "$run/reply-$1"
          cat "$run/reply-$1"
        }
        # A whole tool call: asks, and runs the command only when it is allowed.
        call() {
          tool "$1" "$2" "$3"
          case "$(ask "$1" "$2" "$3")" in
            *allow*) echo ran >> "$run/ran-$1"; answer "$1" "output of $1" ;;
            *) answer "$1" "denied" true ;;
          esac
        }
        . "$dir/scenario"
        """;

    private readonly string _directory;

    public AgentClaudeStub(string directory)
    {
        _directory = directory;
        ProgramPath = Path.Combine(directory, "claude");
        File.WriteAllText(ProgramPath, Program.ReplaceLineEndings("\n") + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(ProgramPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    public string ProgramPath { get; }

    public int RunCount => Directory.GetDirectories(_directory, "run-*").Length;

    /// <summary>The shell commands the next runs carry out.</summary>
    public void SetScenario(string script) =>
        File.WriteAllText(Path.Combine(_directory, "scenario"), script.ReplaceLineEndings("\n") + "\n");

    public string PathOf(int run, string file) => Path.Combine(_directory, $"run-{run}", file);

    public bool Has(int run, string file) => File.Exists(PathOf(run, file));

    public string Read(int run, string file) => File.ReadAllText(PathOf(run, file));

    public string[] Arguments(int run) => File.ReadAllLines(PathOf(run, "args"));

    /// <summary>Waits for a file of a run to have content, which is how a scenario tells how far it is.</summary>
    public async Task<string> WaitForAsync(int run, string file)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (Has(run, file) && Read(run, file) is { Length: > 0 } content && content.EndsWith('\n'))
            {
                return content.Trim();
            }

            await Task.Delay(20);
        }

        throw new TimeoutException($"Run {run} did not write {file}.");
    }
}
