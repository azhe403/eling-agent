using System;

namespace Eling.Desktop.Models;

/// <summary>One bar of the hit histogram; a click narrows the time range to it.</summary>
public sealed record EsBucketBar(
    DateTimeOffset Start,
    DateTimeOffset End,
    long Count,
    double Height)
{
    public string Tooltip => $"{Start:yyyy-MM-dd'T'HH:mm:ss'Z'} \u2014 {Count} hits";
}
