namespace Eling.Desktop.Models;

/// <summary>One restart-policy choice in the Shell Jobs dropdown.</summary>
public sealed class ShellJobPolicyOption
{
    public ShellJobPolicyOption(string value, string label)
    {
        Value = value;
        Label = label;
    }

    /// <summary>The server enum name (Off, Always, UnlessStopped, OnFailure).</summary>
    public string Value { get; }

    /// <summary>The Docker-style label the dashboard shows.</summary>
    public string Label { get; }

    public override string ToString() => Label;
}
