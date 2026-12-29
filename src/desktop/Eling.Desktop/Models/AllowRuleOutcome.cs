namespace Eling.Desktop.Models;

/// <summary>How the backend answered a change to the allow patterns.</summary>
public enum AllowRuleOutcome
{
    Saved,
    Rejected,
    NotFound,
    Unsupported,
    Failed
}
