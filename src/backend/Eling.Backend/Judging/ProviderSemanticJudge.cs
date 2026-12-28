using System.ClientModel;
using System.Diagnostics;
using Eling.Backend.Agent.Services;
using Eling.Core.Memory;
using Microsoft.Extensions.Logging;
using OpenAI;
using OpenAI.Chat;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace Eling.Backend.Judging;

/// <summary>
/// Judges memory relationships with the saved AI provider the judge is set to: an OpenAI-compatible
/// API, or Claude Code for saves only. Recall summaries never start Claude Code.
/// </summary>
/// <remarks>
/// API calls go through a Polly pipeline: a circuit breaker, one retry with a 1.5x timeout, and a
/// per-attempt timeout. Every failure throws; the caller (<c>MemoryService</c>) falls back to the heuristic.
/// </remarks>
public sealed class ProviderSemanticJudge : ISemanticJudge, ISemanticSummarizer
{
    private static readonly ResiliencePropertyKey<int> BaseTimeoutKey = new("BaseTimeout");
    private static readonly ResiliencePropertyKey<int> AttemptIndexKey = new("AttemptIndex");

    // One retry after the first attempt: attempt 2 gets 1.5x the base timeout.
    private const int MaxRetryAttempts = 1;

    // Five consecutive failures open the breaker for 30s, so a down provider stops stalling saves.
    private const int CircuitOpenAfterConsecutiveFailures = 5;
    private static readonly TimeSpan CircuitBreakDuration = TimeSpan.FromSeconds(30);

    private readonly SemanticJudgeStore _semanticStore;
    private readonly ILogger<ProviderSemanticJudge> _logger;
    private readonly SmartSaveOptions _smartSave;
    private readonly ClaudeCodeJudgeCall? _claude;
    private readonly ResiliencePipeline<ClientResult<ChatCompletion>> _resiliencePipeline;

    public ProviderSemanticJudge(
        SemanticJudgeStore store,
        ILogger<ProviderSemanticJudge> logger,
        SmartSaveOptions? options = null,
        ClaudeCodeJudgeCall? claude = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(logger);

        _semanticStore = store;
        _logger = logger;
        _smartSave = options ?? new SmartSaveOptions();
        _claude = claude;
        _resiliencePipeline = BuildPipeline();
    }

    public async Task<SemanticJudgement> JudgeAsync(
        Memory incoming,
        IReadOnlyCollection<Memory> candidates,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(candidates);

        var target = _semanticStore.ActiveTarget() ?? throw new InvalidOperationException("Semantic judge is not configured.");
        if (candidates.Count == 0)
        {
            return new SemanticJudgement(SemanticRelation.Unrelated, 0.0, "no candidates");
        }

        var started = Stopwatch.GetTimestamp();
        _logger.LogDebug(
            "Judge calling model={Model} ({Kind}) for {CandidateCount} candidate(s) of type {IncomingType}",
            target.Model,
            target.Profile.Kind,
            candidates.Count,
            incoming.Type);

        var text = await AskAsync(
            target,
            JudgePrompt.SystemInstructions,
            JudgePrompt.Build(incoming, candidates),
            "Judge",
            candidates.Count,
            cancellationToken);

        // Null means the answer was unusable; the caller treats that as "create".
        var parsed = JudgePrompt.Parse(text, candidates);
        if (parsed is null)
        {
            _logger.LogWarning(
                "Judge returned an unparseable answer after {ElapsedMs} ms ({Length} chars); treating as unrelated",
                ElapsedMs(started),
                text.Length);
            return new SemanticJudgement(SemanticRelation.Unrelated, 0.0, "judge returned an unusable answer");
        }

        var verdict = parsed.GetValueOrDefault();

        // The reason is not logged: it is model-authored and can echo memory text.
        _logger.LogInformation(
            "Judge verdict {Relation} confidence={Confidence:F2} target={TargetId} after {ElapsedMs} ms ({CandidateCount} candidate(s))",
            verdict.Relation,
            verdict.Confidence,
            verdict.TargetId is null ? "none" : verdict.TargetId.Value.Value,
            ElapsedMs(started),
            candidates.Count);

        return verdict;
    }

    public async Task<MemorySummary> SummarizeAsync(
        IReadOnlyCollection<Memory> items,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (items.Count == 0)
        {
            return new MemorySummary([], "judge");
        }

        var target = _semanticStore.ActiveTarget() ?? throw new InvalidOperationException("Semantic judge is not configured.");

        // Claude Code is started for saves only; a recall falls back to the deterministic index.
        if (target.Profile.Kind == LlmProviderKind.ClaudeCode)
        {
            return new MemorySummary([], "judge");
        }

        var started = Stopwatch.GetTimestamp();
        _logger.LogDebug("Recall summary calling model={Model} for {ItemCount} item(s)", target.Model, items.Count);

        var text = await AskAsync(
            target,
            RecallSummaryPrompt.SystemInstructions,
            RecallSummaryPrompt.Build(items),
            "Recall summary",
            items.Count,
            cancellationToken);

        var paragraphs = RecallSummaryPrompt.Parse(text);
        if (paragraphs.Count == 0)
        {
            // Not an error: the caller falls back to the deterministic digest.
            _logger.LogWarning(
                "Recall summary returned an unusable answer after {ElapsedMs} ms ({Length} chars)",
                ElapsedMs(started),
                text.Length);
            return new MemorySummary([], "judge");
        }

        _logger.LogInformation(
            "Recall summary produced {ParagraphCount} paragraph(s) after {ElapsedMs} ms ({ItemCount} item(s))",
            paragraphs.Count,
            ElapsedMs(started),
            items.Count);

        return new MemorySummary(paragraphs, "judge");
    }

    /// <summary>
    /// Makes one small judge call with two made-up records, to check that a provider answers the way
    /// the judge needs. The call is real, so it is only made when the user asks for it.
    /// </summary>
    public async Task<JudgeProbeResult> ProbeAsync(SemanticJudgeTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);

        var incoming = new Memory(MemoryType.Fact, "Alpha service listens on port 1111.");
        var candidate = new Memory(MemoryType.Fact, "Beta service listens on port 2222.");
        var started = Stopwatch.GetTimestamp();
        try
        {
            var text = await AskAsync(
                target,
                JudgePrompt.SystemInstructions,
                JudgePrompt.Build(incoming, [candidate]),
                "Judge test",
                1,
                cancellationToken);
            var parsed = JudgePrompt.Parse(text, [candidate]);
            return parsed is null
                ? new JudgeProbeResult(false, "The provider answered, but not in the form the judge needs.")
                : new JudgeProbeResult(true, $"The judge answered \"{parsed.GetValueOrDefault().Relation}\" in {ElapsedMs(started)} ms.");
        }
        catch (TimeoutException)
        {
            return new JudgeProbeResult(false, $"The provider did not answer within {EffectiveSeconds(target)} seconds.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Logged by type; the message of a failed call can echo the response.
            _logger.LogWarning("The judge test failed ({Reason})", ex.GetType().Name);
            return new JudgeProbeResult(false, $"The provider could not be used ({ex.GetType().Name}). See the backend log.");
        }
    }

    /// <summary>Runs one judge question on the target's kind of provider and returns the answer text.</summary>
    private Task<string> AskAsync(
        SemanticJudgeTarget target,
        string systemPrompt,
        string userPrompt,
        string operation,
        int itemCount,
        CancellationToken cancellationToken) =>
        target.Profile.Kind == LlmProviderKind.ClaudeCode
            ? AskClaudeAsync(target, systemPrompt, userPrompt, cancellationToken)
            : AskApiAsync(target, systemPrompt, userPrompt, operation, itemCount, cancellationToken);

    private Task<string> AskClaudeAsync(
        SemanticJudgeTarget target,
        string systemPrompt,
        string userPrompt,
        CancellationToken cancellationToken)
    {
        if (_claude is null)
        {
            throw new InvalidOperationException("Claude Code is not available to the semantic judge.");
        }

        return _claude.AskAsync(
            target.Profile,
            target.Model,
            systemPrompt,
            userPrompt,
            TimeSpan.FromSeconds(EffectiveSeconds(target)),
            cancellationToken);
    }

    private Task<string> AskApiAsync(
        SemanticJudgeTarget target,
        string systemPrompt,
        string userPrompt,
        string operation,
        int itemCount,
        CancellationToken cancellationToken)
    {
        var client = CreateClient(target.Profile.BaseUrl!, target.Model, target.Profile.ApiKey ?? string.Empty);
        var messages = new List<ChatMessage>
        {
            new SystemChatMessage(systemPrompt),
            new UserChatMessage(userPrompt),
        };
        return CompleteChatAsync(client, messages, EffectiveSeconds(target), operation, itemCount, cancellationToken);
    }

    /// <summary>The stored timeout, or the default of the target's kind; the API default follows SmartSaveOptions.</summary>
    private int EffectiveSeconds(SemanticJudgeTarget target) =>
        target.TimeoutSeconds is > 0
            ? target.TimeoutSeconds.Value
            : SemanticJudgeTimeouts.ForKind(target.Profile.Kind, (int)_smartSave.InitialJudgeTimeout.TotalSeconds);

    private static ChatClient CreateClient(string baseUrl, string model, string apiKey)
        => new(
            model,
            new ApiKeyCredential(string.IsNullOrEmpty(apiKey) ? "no-key" : apiKey),
            new OpenAIClientOptions { Endpoint = new Uri(baseUrl.TrimEnd('/') + "/") });

    /// <summary>
    /// Runs one chat completion through the resilience pipeline and returns its text parts. Every
    /// failure throws, on purpose: the caller owns the fallback.
    /// </summary>
    private async Task<string> CompleteChatAsync(
        ChatClient client,
        List<ChatMessage> messages,
        int baseSeconds,
        string operation,
        int itemCount,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var context = ResilienceContextPool.Shared.Get(cancellationToken);
        try
        {
            context.Properties.Set(BaseTimeoutKey, baseSeconds);
            var completion = await _resiliencePipeline.ExecuteAsync(
                async ctx => await client.CompleteChatAsync(messages, cancellationToken: ctx.CancellationToken),
                context);

            // A text part is what the stable surface exposes; non-text parts are null here.
            return string.Concat(completion.Value.Content
                .Select(part => part.Text)
                .Where(value => !string.IsNullOrEmpty(value)));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation(
                "{Operation} cancelled by caller after {ElapsedMs} ms (budget {BudgetMs} ms); caller will fall back",
                operation,
                ElapsedMs(started),
                (int)_smartSave.JudgeTimeout.TotalMilliseconds);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "{Operation} call failed after {ElapsedMs} ms for {ItemCount} item(s)",
                operation,
                ElapsedMs(started),
                itemCount);
            throw;
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    private ResiliencePipeline<ClientResult<ChatCompletion>> BuildPipeline()
        => new ResiliencePipelineBuilder<ClientResult<ChatCompletion>>()
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<ClientResult<ChatCompletion>>
            {
                FailureRatio = 1.0,
                SamplingDuration = TimeSpan.FromSeconds(60),
                MinimumThroughput = CircuitOpenAfterConsecutiveFailures,
                BreakDuration = CircuitBreakDuration,
                ShouldHandle = new PredicateBuilder<ClientResult<ChatCompletion>>()
                    .Handle<HttpRequestException>()
                    .Handle<ClientResultException>()
                    .Handle<TimeoutRejectedException>(),
            })
            .AddRetry(new RetryStrategyOptions<ClientResult<ChatCompletion>>
            {
                MaxRetryAttempts = MaxRetryAttempts,
                Delay = TimeSpan.FromMilliseconds(200),
                MaxDelay = TimeSpan.FromSeconds(1),
                BackoffType = DelayBackoffType.Exponential,
                ShouldHandle = new PredicateBuilder<ClientResult<ChatCompletion>>()
                    .Handle<HttpRequestException>()
                    .Handle<ClientResultException>()
                    .Handle<TimeoutRejectedException>(),
                OnRetry = args =>
                {
                    // Escalates the attempt index read by the timeout generator below.
                    args.Context.Properties.Set(AttemptIndexKey, args.AttemptNumber + 1);
                    _logger.LogInformation(
                        "Judge attempt {Attempt} failed ({Reason}); retrying with escalated timeout",
                        args.AttemptNumber + 1,
                        args.Outcome.Exception?.GetType().Name ?? "unknown");
                    return default;
                },
            })
            .AddTimeout(new TimeoutStrategyOptions
            {
                TimeoutGenerator = args =>
                {
                    var baseSeconds = args.Context.Properties.TryGetValue(BaseTimeoutKey, out var b) ? b : 10;
                    var attempt = args.Context.Properties.TryGetValue(AttemptIndexKey, out var a) ? a : 0;
                    var seconds = attempt switch
                    {
                        0 => baseSeconds,
                        _ => (int)Math.Ceiling(baseSeconds * 1.5)
                    };
                    return ValueTask.FromResult(TimeSpan.FromSeconds(seconds));
                },
            })
            .Build();

    private static long ElapsedMs(long started)
        => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
