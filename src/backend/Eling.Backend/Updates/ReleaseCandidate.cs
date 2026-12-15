namespace Eling.Backend.Updates;

/// <summary>
/// A release selected as the update candidate: newest non-draft on the channel.
/// </summary>
public sealed record ReleaseCandidate
{
    /// <summary>Release tag as published (for example <c>v0.1.0-pre.32</c>).</summary>
    public string Tag { get; init; } = string.Empty;

    /// <summary>Link to the release page, when provided.</summary>
    public string? Url { get; init; }

    /// <summary>Excerpt of the release notes, when provided.</summary>
    public string? Notes { get; init; }

    /// <summary>Published assets, used to pick and download the platform payload.</summary>
    public IReadOnlyList<ReleaseAsset> Assets { get; init; } = [];
}

/// <summary>
/// One downloadable release asset: the name the platform mapping matches on,
/// its download URL, the SHA-256 digest GitHub publishes for it, and its size.
/// </summary>
public sealed record ReleaseAsset
{
    /// <summary>Asset file name (for example <c>eling-backend-win-x64.zip</c>).</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Direct download URL, when published.</summary>
    public string? Url { get; init; }

    /// <summary>Published digest, <c>sha256:&lt;hex&gt;</c> when GitHub provides one.</summary>
    public string? Digest { get; init; }

    /// <summary>Asset size in bytes, zero when unknown.</summary>
    public long Size { get; init; }
}
