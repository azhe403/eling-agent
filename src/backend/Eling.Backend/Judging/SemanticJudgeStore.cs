using System.Text.Json;
using Eling.Backend.Agent;
using Eling.Backend.Agent.Services;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Judging;

/// <summary>
/// Reads and writes the semantic judge settings in <c>&lt;user-scope&gt;/config/semantic-judge.json</c>.
/// </summary>
/// <remarks>
/// No endpoint or key is kept here: the judge calls a saved AI provider. A null value in an update keeps the stored one.
/// </remarks>
public sealed class SemanticJudgeStore
{
    private const string FileName = "semantic-judge.json";

    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly ProviderStore _providers;
    private readonly ILogger<SemanticJudgeStore> _logger;

    private SemanticJudgeConfig _semanticConfig = new();

    public SemanticJudgeStore(UserScope userScope, ProviderStore providers, ILogger<SemanticJudgeStore> logger)
    {
        ArgumentNullException.ThrowIfNull(userScope);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(logger);

        _providers = providers;
        _logger = logger;
        _filePath = Path.Combine(userScope.ConfigDirectory, FileName);
        Load();
        EnsureTemplate();
        MigrateLegacy();
    }

    /// <summary>
    /// The on-disk starting point. Empty strings keep the provider and model keys visible in the
    /// file; they still read as "not configured".
    /// </summary>
    private static readonly SemanticJudgeConfig Template = new()
    {
        Enabled = false,
        ProviderId = string.Empty,
        Model = string.Empty,
    };

    public SemanticJudgeView GetView()
    {
        lock (_gate)
        {
            return ToView(_semanticConfig);
        }
    }

    /// <summary>Merges a partial update. A provider choice must name a saved provider.</summary>
    /// <exception cref="ProviderRequestException">The provider, model or timeout is not acceptable.</exception>
    public SemanticJudgeView Update(bool? enabled = null, string? providerId = null, string? model = null, int? timeoutSeconds = null)
    {
        lock (_gate)
        {
            if (timeoutSeconds is < 1)
            {
                throw new ProviderRequestException("The timeout must be at least one second.");
            }

            var cleanModel = model is null ? _semanticConfig.Model : model.Trim();
            if (cleanModel?.StartsWith('-') == true)
            {
                throw new ProviderRequestException("The model name cannot start with a dash.");
            }

            _semanticConfig = _semanticConfig with
            {
                Enabled = enabled ?? _semanticConfig.Enabled,
                ProviderId = providerId is null ? _semanticConfig.ProviderId : ChosenProviderId(providerId),
                Model = cleanModel,
                TimeoutSeconds = timeoutSeconds ?? _semanticConfig.TimeoutSeconds,
            };

            Save();
            return ToView(_semanticConfig);
        }
    }

    /// <summary>The provider and model the judge calls right now; null while it is disabled or not configured.</summary>
    public SemanticJudgeTarget? ActiveTarget()
    {
        lock (_gate)
        {
            return _semanticConfig.Enabled
                ? Resolve(_semanticConfig.ProviderId, _semanticConfig.Model, _semanticConfig.TimeoutSeconds, out _)
                : null;
        }
    }

    /// <summary>Resolves values sent with a test. They are used without being saved; a null value keeps the stored one.</summary>
    public SemanticJudgeTarget? ResolveUnsaved(string? providerId, string? model, out string? problem)
    {
        lock (_gate)
        {
            return Resolve(providerId ?? _semanticConfig.ProviderId, model ?? _semanticConfig.Model, _semanticConfig.TimeoutSeconds, out problem);
        }
    }

    private string ChosenProviderId(string providerId)
    {
        var trimmed = providerId.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        return LlmProviderId.TryParse(trimmed, out var id) && _providers.GetList().Find(id) is not null
            ? id.Value
            : throw new ProviderRequestException("Choose an AI provider that is saved.");
    }

    /// <summary>Null, with the reason in <paramref name="problem"/>, when the provider or model cannot be used.</summary>
    private SemanticJudgeTarget? Resolve(string? providerId, string? model, int? timeoutSeconds, out string? problem)
    {
        problem = null;
        if (!LlmProviderId.TryParse(providerId, out var id))
        {
            problem = "Choose an AI provider.";
            return null;
        }

        if (_providers.GetList().Find(id) is not { } profile)
        {
            problem = "The AI provider was removed. Choose another one.";
            return null;
        }

        if (!profile.Enabled)
        {
            problem = "The AI provider is disabled. Enable it or choose another one.";
            return null;
        }

        if (profile.Kind == LlmProviderKind.Api && string.IsNullOrWhiteSpace(profile.BaseUrl))
        {
            problem = "The AI provider has no base URL yet.";
            return null;
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            problem = "Choose a model.";
            return null;
        }

        return new SemanticJudgeTarget
        {
            Profile = profile,
            Model = model.Trim(),
            TimeoutSeconds = timeoutSeconds,
        };
    }

    private SemanticJudgeView ToView(SemanticJudgeConfig config)
    {
        var target = Resolve(config.ProviderId, config.Model, config.TimeoutSeconds, out var problem);
        var profile = LlmProviderId.TryParse(config.ProviderId, out var id) ? _providers.GetList().Find(id) : null;
        return new SemanticJudgeView
        {
            Enabled = config.Enabled,
            ProviderId = profile?.Id.Value,
            ProviderName = profile?.Name,
            ProviderKind = profile is null ? null : ProviderKindWire.Format(profile.Kind),
            Model = string.IsNullOrWhiteSpace(config.Model) ? null : config.Model,
            TimeoutSeconds = config.TimeoutSeconds ?? SemanticJudgeTimeouts.ForKind(profile?.Kind ?? LlmProviderKind.Api),
            IsConfigured = config.Enabled && target is not null,
            Problem = problem,
        };
    }

    /// <summary>
    /// Moves an endpoint and key from an older file into a saved provider. The file keeps them
    /// until that has worked, so a failure loses nothing and the next start tries again.
    /// </summary>
    private void MigrateLegacy()
    {
        lock (_gate)
        {
            if (IsBlank(_semanticConfig.BaseUrl) && IsBlank(_semanticConfig.ApiKey))
            {
                return;
            }

            var providerId = LegacySemanticJudgeMigration.MoveToProvider(_providers, _semanticConfig, _logger);
            if (providerId is null)
            {
                return;
            }

            _semanticConfig = _semanticConfig with
            {
                ProviderId = IsBlank(_semanticConfig.ProviderId) ? providerId : _semanticConfig.ProviderId,
                BaseUrl = null,
                ApiKey = null,
            };
            Save();
        }
    }

    private static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return;
            }

            var config = JsonSerializer.Deserialize<SemanticJudgeConfig>(
                File.ReadAllText(_filePath),
                SemanticJudgeJsonContext.Default.SemanticJudgeConfig);

            if (config is not null)
            {
                _semanticConfig = config;
            }
        }
        catch (Exception ex)
        {
            // A corrupt file must not take the backend down: it reads as "not configured".
            _logger.LogWarning(ex, "Failed to read semantic judge config from {Path}", _filePath);
        }
    }

    /// <summary>Writes the template when the file is absent. A corrupt file is left for inspection.</summary>
    private void EnsureTemplate()
    {
        if (File.Exists(_filePath))
        {
            return;
        }

        Write(Template);
        _logger.LogInformation("Created semantic judge config template at {Path}", _filePath);
    }

    private void Save() => Write(_semanticConfig);

    private void Write(SemanticJudgeConfig config)
    {
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(
                _filePath,
                JsonSerializer.Serialize(Persisted(config), SemanticJudgeJsonContext.Default.SemanticJudgeConfig));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write semantic judge config to {Path}", _filePath);
        }
    }

    /// <summary>Legacy values are written only while they are still needed, so a migrated file drops them.</summary>
    private static SemanticJudgeConfig Persisted(SemanticJudgeConfig config) => config with
    {
        BaseUrl = IsBlank(config.BaseUrl) ? null : config.BaseUrl,
        ApiKey = IsBlank(config.ApiKey) ? null : config.ApiKey,
    };
}
