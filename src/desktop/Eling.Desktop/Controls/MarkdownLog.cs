using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Controls;

/// <summary>Logger lookup for controls, which XAML creates without constructor injection.</summary>
internal static class MarkdownLog
{
    public static ILogger? Current =>
        (Application.Current as App)?.Services?.GetService<ILogger<MarkdownMessageView>>();
}
