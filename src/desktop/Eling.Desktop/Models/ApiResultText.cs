namespace Eling.Desktop.Models;

public static class ApiResultText
{
    /// <summary>What failed, followed by the backend's own reason when it gave one.</summary>
    public static string Describe<T>(this ApiResult<T> result, string what) =>
        result.Error.Length > 0 ? $"{what}: {result.Error}" : $"{what}.";
}
