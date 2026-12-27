using System;

namespace Eling.Desktop.Models;

/// <summary>The stretch of time a search is limited to.</summary>
public sealed record EsTimeRange(
    DateTimeOffset Start,
    DateTimeOffset End);
