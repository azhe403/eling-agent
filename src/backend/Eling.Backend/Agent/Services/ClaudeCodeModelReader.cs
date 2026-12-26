using System.Text.Json;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services.Claude;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Asks the installed Claude Code which models it offers, which version each name stands for and
/// how large its context is. It answers without sending a message to a model, so this uses nothing
/// of the user's plan.
/// </summary>
public sealed class ClaudeCodeModelReader(
    IClaudeCodeProcess process,
    ClaudeCodeLocator locator,
    ILogger<ClaudeCodeModelReader> logger)
{
    private const string DefaultModel = "default";
    private const string ListId = "eling-list.";
    private const string ChooseId = "eling-model-";
    private const string UsageId = "eling-usage-";

    /// <summary>Each model takes most of a second, and there can be some twenty.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>The names <c>claude --model</c> accepts besides full model names. Its own list leaves some of them out.</summary>
    private static readonly IReadOnlyList<string> Aliases =
        ["default", "best", "fable", "opus", "sonnet", "haiku", "opus[1m]", "sonnet[1m]", "opusplan"];

    /// <summary>No settings file, server or tool is loaded, because nothing is run.</summary>
    private static readonly IReadOnlyList<string> Arguments =
    [
        "-p",
        "--input-format", "stream-json",
        "--output-format", "stream-json",
        "--verbose",
        "--no-session-persistence",
        "--strict-mcp-config",
        "--setting-sources", string.Empty,
        "--tools", string.Empty
    ];

    /// <summary>Never fails; without an answer the names are the ones every version knows.</summary>
    /// <param name="programPath">The path the user entered, or null to search for the program.</param>
    /// <param name="chosen">The provider's own model, asked too because it can be missing in the list.</param>
    /// <param name="ct">Stops the program.</param>
    public async Task<ClaudeCodeModels> ReadAsync(string? programPath, string? chosen, CancellationToken ct)
    {
        var names = Aliases.ToList();
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (locator.Resolve(programPath).Path is not { } path)
        {
            return new ClaudeCodeModels(names, sizes, labels);
        }

        try
        {
            var offered = ReadOffered(await AskAsync(path, [Question(ListId, new { subtype = "initialize" })], ct));
            names = [.. names.Concat(offered.Select(model => model.Name)).Where(ClaudeArguments.IsModel).Distinct()];
            var asked = names.Append(chosen ?? DefaultModel).Where(ClaudeArguments.IsModel).Distinct().ToList();
            var answers = await AskAsync(path, [.. asked.SelectMany(AskAbout)], ct);
            for (var index = 0; index < asked.Count; index++)
            {
                if (!answers.TryGetValue($"{ChooseId}{index}.", out var choice))
                {
                    continue;
                }

                if (!choice.IsSuccess)
                {
                    // The account cannot use it. The model before it is still chosen, so the usage is not its own.
                    names.Remove(asked[index]);
                    continue;
                }

                AddUsage(asked[index], answers.GetValueOrDefault($"{UsageId}{index}."), offered, sizes, labels);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Claude Code did not tell about its models");
        }

        if (sizes.TryGetValue(DefaultModel, out var size))
        {
            sizes[string.Empty] = size;
        }

        if (labels.TryGetValue(DefaultModel, out var label))
        {
            labels[string.Empty] = label;
        }

        return new ClaudeCodeModels(names, sizes, labels);
    }

    private static IEnumerable<ClaudeCodeQuestion> AskAbout(string model, int index) =>
    [
        Question($"{ChooseId}{index}.", new { subtype = "set_model", model }),
        Question($"{UsageId}{index}.", new { subtype = "get_context_usage" })
    ];

    private static ClaudeCodeQuestion Question(string id, object request) =>
        new(id, JsonSerializer.Serialize(new { type = "control_request", request_id = id, request }));

    private static void AddUsage(
        string model,
        Answer? usage,
        IReadOnlyList<OfferedModel> offered,
        Dictionary<string, long> sizes,
        Dictionary<string, string> labels)
    {
        if (usage is not { IsSuccess: true, Content.ValueKind: JsonValueKind.Object })
        {
            return;
        }

        if (usage.Content.TryGetProperty("rawMaxTokens", out var max) && max.ValueKind == JsonValueKind.Number
            && max.TryGetInt64(out var size) && size > 0)
        {
            sizes[model] = size;
        }

        if (Text(usage.Content, "model") is { } version
            && (offered.FirstOrDefault(other => other.Version == version && other.Name != DefaultModel)?.Label ?? version) is var label
            && label != model)
        {
            labels[model] = label;
        }
    }

    private static List<OfferedModel> ReadOffered(Dictionary<string, Answer> answers)
    {
        if (answers.GetValueOrDefault(ListId) is not { IsSuccess: true, Content.ValueKind: JsonValueKind.Object } answer
            || !answer.Content.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return
        [
            .. models.EnumerateArray()
                .Where(model => model.ValueKind == JsonValueKind.Object && Text(model, "value") is not null)
                .Select(model => new OfferedModel(Text(model, "value")!, Text(model, "resolvedModel"), Text(model, "displayName")))
        ];
    }

    private static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    /// <summary>The answers by the id of their question.</summary>
    private async Task<Dictionary<string, Answer>> AskAsync(string path, IReadOnlyList<ClaudeCodeQuestion> questions, CancellationToken ct)
    {
        var output = (await process.AskAsync(path, Arguments, questions, Timeout, ct)).StandardOutput;
        var answers = new Dictionary<string, Answer>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var json = JsonDocument.Parse(line);
                if (json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("response", out var answer) && answer.ValueKind == JsonValueKind.Object
                    && Text(answer, "request_id") is { } id)
                {
                    answers[id] = new Answer(
                        Text(answer, "subtype") == "success",
                        answer.TryGetProperty("response", out var content) ? content.Clone() : default);
                }
            }
            catch (JsonException ex)
            {
                // Without the line, which can name the user's account.
                logger.LogDebug("A line of Claude Code is not JSON ({Reason})", ex.GetType().Name);
            }
        }

        return answers;
    }

    private sealed record Answer(
        bool IsSuccess,
        JsonElement Content);

    private sealed record OfferedModel(
        string Name,
        string? Version,
        string? Label);
}
