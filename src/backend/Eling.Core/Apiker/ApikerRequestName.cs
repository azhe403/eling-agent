namespace Eling.Core.Apiker;

/// <summary>
/// Request names never repeat the method: the dashboard shows it as its own
/// badge beside the name. Spec operation ids often carry the method
/// ("GET /users"), so it is stripped; an ordinary name such as
/// "Get List Users" is left untouched (the match is case-sensitive).
/// </summary>
public static class ApikerRequestName
{
    private static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    /// <summary>Drops a leading "METHOD " (upper case plus one space) when there is one.</summary>
    public static string StripMethodPrefix(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var method in Methods)
        {
            var prefix = method + " ";
            if (name.StartsWith(prefix, StringComparison.Ordinal))
                return name[prefix.Length..];
        }
        return name;
    }
}
