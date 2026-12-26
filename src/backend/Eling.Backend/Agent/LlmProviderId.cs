using System.Text.Json.Serialization;
using Eling.Backend.Converters;

namespace Eling.Backend.Agent;

/// <summary>Identifies one chat provider profile. Written as a plain lowercase ULID string everywhere.</summary>
[JsonConverter(typeof(LlmProviderIdJsonConverter))]
public readonly record struct LlmProviderId
{
    public string Value { get; }

    public LlmProviderId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!System.Ulid.TryParse(value, out _))
        {
            throw new ArgumentException("Invalid ULID format.", nameof(value));
        }

        Value = value.ToLowerInvariant();
    }

    public static LlmProviderId NewId() => new(System.Ulid.NewUlid().ToString());

    public static LlmProviderId Parse(string value) => new(value);

    public static bool TryParse(string? value, out LlmProviderId result)
    {
        if (string.IsNullOrWhiteSpace(value) || !System.Ulid.TryParse(value, out _))
        {
            result = default;
            return false;
        }

        result = new LlmProviderId(value);
        return true;
    }

    public override string ToString() => Value ?? string.Empty;
}
