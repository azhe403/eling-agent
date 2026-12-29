namespace DevRelay;

/// <summary>
/// Answers whether a backend on the dashboard port serves its health route.
/// </summary>
internal static class DevBackendHealth
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(2) };

    public static async Task<bool> IsHealthyAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await Client.GetAsync($"http://127.0.0.1:{port}/health", cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The probe timed out: the port accepts nothing useful.
            return false;
        }
    }
}
