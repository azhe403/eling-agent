namespace Eling.Backend.Bootstrap;

/// <summary>
/// Which process home runs the dashboard dev server.
/// </summary>
/// <remarks>
/// <see cref="ShellJob"/> is the default; <see cref="Backend"/> is the revert
/// path, selected only by an explicit <c>backend</c> value. An unknown value
/// must never select the legacy path by accident.
/// </remarks>
internal enum FrontendSpawner
{
    ShellJob,
    Backend
}
