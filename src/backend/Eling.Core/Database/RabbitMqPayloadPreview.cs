using System.Text;

namespace Eling.Core.Database;

/// <summary>
/// The most of a published payload an approval card may show. The approver sees
/// what will be sent; the request is not a way to read messages back.
/// </summary>
public static class RabbitMqPayloadPreview
{
    public const int MaxBytes = 1024;

    public static string Cap(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= MaxBytes) return text;
        return Encoding.UTF8.GetString(bytes, 0, MaxBytes) + "…";
    }
}
