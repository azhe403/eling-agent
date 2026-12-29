using System;
using System.Threading.Tasks;

namespace Eling.Desktop.Models;

/// <summary>One saved allow pattern in the list of the chat view.</summary>
public sealed class AllowRuleRow(string pattern, Func<string, Task> remove)
{
    public string Pattern { get; } = pattern;

    public Task RemoveAsync() => remove(Pattern);
}
