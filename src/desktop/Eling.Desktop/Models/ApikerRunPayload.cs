using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>What one run sends, as <c>POST /api/apiker/run</c> and <c>run/curl</c> read it.</summary>
public sealed record ApikerRunPayload(
    string RequestId,
    string? Body,
    IReadOnlyDictionary<string, string> Query,
    IReadOnlyDictionary<string, string> Variables,
    string? BodyType,
    IReadOnlyList<ApikerFormFieldInput> FormFields,
    string? Env);
