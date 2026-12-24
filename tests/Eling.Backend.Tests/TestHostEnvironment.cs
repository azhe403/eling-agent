using System.Runtime.CompilerServices;

namespace Eling.Backend.Tests;

/// <summary>
/// Settings every host started by this test run needs, including the backend
/// processes it launches.
/// </summary>
internal static class TestHostEnvironment
{
    /// <summary>
    /// Each host watches its appsettings files, and on Linux every watch takes
    /// one of the user's inotify instances (128 by default), which the suite
    /// runs out of. No test edits those files.
    /// </summary>
    [ModuleInitializer]
    internal static void DisableConfigurationReload()
        => Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
}
