using System.Diagnostics;
using Serilog.Core;
using Serilog.Events;

namespace Eling.Core.Logging;

/// <summary>
/// Stamps a log event with the FILE and LINE of the code that logged it, so a
/// warning or error found in the log points straight at its origin.
/// </summary>
/// <remarks>
/// <para>
/// Resolving this needs a stack walk with file info (the PDB), which costs far
/// more than the other enrichers - so by default it runs only at
/// <see cref="LogEventLevel.Warning"/> and above, where triage actually needs
/// the origin. Below the threshold the properties are written as
/// <see cref="Fallback"/> so the output template stays readable. Information
/// and Debug lines still carry <c>SourceContext</c> (the class name), which in
/// this codebase maps to the file name anyway.
/// </para>
/// <para>
/// Only the file NAME is written, never the directory: absolute machine paths
/// do not belong in a shared log. When the PDB is unavailable (for example a
/// trimmed publish) the frame resolves no file and the fallback is written.
/// </para>
/// </remarks>
public sealed class CallerInfoEnricher : ILogEventEnricher
{
    /// <summary>The log-event property carrying the file name.</summary>
    public const string FilePropertyName = "SourceFile";

    /// <summary>The log-event property carrying the line number.</summary>
    public const string LinePropertyName = "SourceLine";

    /// <summary>Rendered when the origin is not resolved.</summary>
    public const string Fallback = "-";

    private readonly LogEventLevel _logLevel;

    /// <summary>
    /// Creates the enricher that resolves the origin for Warning and above.
    /// </summary>
    public CallerInfoEnricher()
        : this(LogEventLevel.Warning)
    {
    }

    /// <summary>
    /// Creates the enricher with an explicit threshold. Exists so a test can
    /// pin both sides of the level check.
    /// </summary>
    public CallerInfoEnricher(LogEventLevel minimumLevel)
    {
        _logLevel = minimumLevel;
    }

    /// <inheritdoc />
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        if (logEvent.Level < _logLevel)
        {
            WriteFallback(logEvent, propertyFactory);
            return;
        }

        var origin = ResolveCaller();
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(FilePropertyName, origin.File));
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(LinePropertyName, origin.Line));
    }

    private static void WriteFallback(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(FilePropertyName, Fallback));
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(LinePropertyName, Fallback));
    }

    private static CallerOrigin ResolveCaller()
    {
        var trace = new StackTrace(fNeedFileInfo: true);
        for (var i = 0; i < trace.FrameCount; i++)
        {
            var frame = trace.GetFrame(i);
            var method = frame?.GetMethod();
            if (method is null)
            {
                continue;
            }

            if (IsInfrastructure(method.DeclaringType?.Namespace))
            {
                continue;
            }

            var file = frame!.GetFileName();
            if (string.IsNullOrEmpty(file))
            {
                continue;
            }

            return new CallerOrigin(Path.GetFileName(file), frame.GetFileLineNumber().ToString());
        }

        return CallerOrigin.Unknown;
    }

    /// <summary>One resolved origin; <see cref="Unknown"/> when nothing resolved.</summary>
    private sealed record CallerOrigin(
        string File,
        string Line)
    {
        public static readonly CallerOrigin Unknown = new(Fallback, Fallback);
    }

    /// <summary>
    /// Frames above the call site belong to the framework or to this logger
    /// pipeline, never to the code that logged.
    /// </summary>
    private static bool IsInfrastructure(string? ns) =>
        ns is null
        || ns.StartsWith("System", StringComparison.Ordinal)
        || ns.StartsWith("Microsoft", StringComparison.Ordinal)
        || ns.StartsWith("Serilog", StringComparison.Ordinal)
        || ns.StartsWith("Eling.Core.Logging", StringComparison.Ordinal);
}
