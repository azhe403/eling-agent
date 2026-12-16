using System.Text.Json;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;
using WebPush;

namespace Eling.Core.Notifications;

/// <summary>
/// The VAPID identity browser push signs with: the subject the push service
/// may contact plus the P-256 key pair it verifies. Environment variables win;
/// otherwise one pair is generated and kept in the shared agent directory, so
/// every dashboard origin (dev port, packaged port, another host name) keeps
/// validating the subscriptions it already made. The private key is never
/// returned by an endpoint.
/// </summary>
public sealed class WebPushOptions
{
    /// <summary>Default JWT subject when none is configured.</summary>
    public const string DefaultSubject = "mailto:eling@localhost";

    private const string KeysFileName = "web-push-vapid.json";

    internal WebPushOptions(string subject, string publicKey, string privateKey)
    {
        Subject = subject;
        PublicKey = publicKey;
        PrivateKey = privateKey;
    }

    /// <summary>The JWT subject (mailto: or https URL).</summary>
    public string Subject { get; }

    /// <summary>Base64url P-256 public key; also the service worker's applicationServerKey.</summary>
    public string PublicKey { get; }

    /// <summary>Base64url P-256 private key. Backend only.</summary>
    public string PrivateKey { get; }

    /// <summary>True when the channel is switched off for this machine.</summary>
    public static bool IsDisabled =>
        string.Equals(Environment.GetEnvironmentVariable("ELING_WEB_PUSH_DISABLED"), "1", StringComparison.Ordinal);

    /// <summary>
    /// Resolves the identity, generating and persisting a pair on first use.
    /// Returns null when disabled or when no usable keys can be obtained - the
    /// channel is optional and must never fail a host's startup.
    /// </summary>
    public static WebPushOptions? Resolve(string directory, ILogger? logger = null)
    {
        if (IsDisabled) return null;

        var subject = Environment.GetEnvironmentVariable("ELING_WEB_PUSH_SUBJECT");
        if (string.IsNullOrWhiteSpace(subject)) subject = DefaultSubject;

        try
        {
            var publicKey = Environment.GetEnvironmentVariable("ELING_WEB_PUSH_PUBLIC_KEY");
            var privateKey = Environment.GetEnvironmentVariable("ELING_WEB_PUSH_PRIVATE_KEY");
            if (!string.IsNullOrWhiteSpace(publicKey) && !string.IsNullOrWhiteSpace(privateKey))
            {
                return new WebPushOptions(subject, publicKey.Trim(), privateKey.Trim());
            }

            var path = Path.Combine(directory, KeysFileName);
            if (File.Exists(path))
            {
                var stored = JsonSerializer.Deserialize<VapidKeyDocument>(File.ReadAllText(path), JsonDefaults.Shared);
                if (!string.IsNullOrWhiteSpace(stored?.PublicKey) && !string.IsNullOrWhiteSpace(stored.PrivateKey))
                {
                    return new WebPushOptions(subject, stored.PublicKey, stored.PrivateKey);
                }
            }

            var generated = VapidHelper.GenerateVapidKeys();
            Directory.CreateDirectory(directory);
            var tempPath = path + ".tmp";
            File.WriteAllText(
                tempPath,
                JsonSerializer.Serialize(new VapidKeyDocument(generated.PublicKey, generated.PrivateKey), JsonDefaults.Shared));
            File.Move(tempPath, path, overwrite: true);
            return new WebPushOptions(subject, generated.PublicKey, generated.PrivateKey);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Web push VAPID keys could not be resolved; browser push stays disabled.");
            return null;
        }
    }

    private sealed record VapidKeyDocument(
        string PublicKey,
        string PrivateKey);
}
