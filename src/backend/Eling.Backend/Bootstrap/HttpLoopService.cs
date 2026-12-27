using Eling.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Bootstrap;

public sealed class HttpLoopService : BackgroundService
{
    private readonly AppServices _appServices;
    private readonly ProjectContext _projectContext;
    private readonly HttpLoopOptions _httpLoopOptions;
    private readonly ILoggerFactory _loggerFactory;
    private readonly IHostApplicationLifetime _hostLifetime;
    private readonly ILogger _logger;

    public HttpLoopService(
        AppServices shared,
        ProjectContext context,
        HttpLoopOptions options,
        ILoggerFactory loggerFactory,
        IHostApplicationLifetime lifetime)
    {
        _appServices = shared;
        _projectContext = context;
        _httpLoopOptions = options;
        _loggerFactory = loggerFactory;
        _hostLifetime = lifetime;
        _logger = loggerFactory.CreateLogger<HttpLoopService>();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("HttpLoopService starting");
        var isDevMode = DevModeDetector.IsDevMode();
        _logger.LogInformation("HttpLoopService isDevMode={IsDevMode}", isDevMode);
        try
        {
            var exitCode = await HttpLoop.RunAsync(
                _appServices,
                _projectContext,
                _httpLoopOptions.DashboardPort,
                isDevMode,
                _loggerFactory,
                stoppingToken);
            if (exitCode != 0)
            {
                // The loop already logged why (a deterministic startup failure):
                // stop the host instead of idling without an HTTP host.
                Environment.ExitCode = exitCode;
                _hostLifetime.StopApplication();
                return;
            }
            _logger.LogInformation("HttpLoopService completed normally");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "HttpLoopService failed");
            throw;
        }
    }
}
