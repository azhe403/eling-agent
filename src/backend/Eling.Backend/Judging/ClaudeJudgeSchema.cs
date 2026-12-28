namespace Eling.Backend.Judging;

/// <summary>The JSON Schema Claude Code must answer the judge with.</summary>
public static class ClaudeJudgeSchema
{
    public const string Json = """
        {"type":"object","properties":{"relation":{"type":"string","enum":["identical","revision","contradiction","superset","subset","unrelated"]},"confidence":{"type":"number"},"reason":{"type":"string"},"target":{"type":"string"}},"required":["relation","confidence","reason","target"]}
        """;
}
