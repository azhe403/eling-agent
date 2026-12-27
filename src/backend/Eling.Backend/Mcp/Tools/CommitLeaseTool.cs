using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Eling.Core.Git;
using Eling.Core.CommitLease;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// Takes the commit lease for the calling session on the current checkout and
/// branch: the slot that tells sibling chats on the same working tree not to
/// sweep this session's uncommitted work into a commit. The preflight conflict
/// check is folded into the claim itself, so one call answers both "is it safe"
/// and "may I stage". First-write-wins; a second lessee soft-fails and receives
/// the holder's session, lease age and description instead of an error.
/// </summary>
/// <remarks>
/// Checkout is the working-copy root resolved via
/// <see cref="GitRepositoryResolver.ResolveWorkingCopyRoot"/> from the injected
/// working directory (default <see cref="Directory.GetCurrentDirectory"/>), so
/// leases taken from any subdirectory of a working copy key to that
/// working copy's root. A linked worktree keys by the worktree path,
/// distinct from the main checkout. A path outside every git repository
/// falls back to the working directory itself, keyed by that directory.
/// <para>
/// <c>branch</c> is optional: it is discovered via <c>git branch --show-current</c>
/// when omitted or blank. When the branch cannot be discovered (git missing,
/// detached HEAD, or a non-git directory) the fail-safe scope is every branch
/// of the checkout - a foreign live commit lease anywhere in the checkout marks
/// the verdict red and blocks the claim, exactly as for a discovered branch.
/// </para>
/// <para>
/// The <c>verdict</c> is <c>green</c> when no live foreign commit lease exists
/// on the scope and no foreign file lease intersects the requested paths;
/// otherwise <c>red</c>. Acquiring the slot does not itself stage anything.
/// A <c>verdict</c> of <c>red</c> on an acquired lease means foreign file
/// leases collide with the paths of this commit: you hold the slot, but stage
/// nothing until they clear (or stop and report). A <c>verdict</c> of
/// <c>red</c> with <c>acquired: false</c> means a foreign live commit lease
/// holds the slot: do not stage; stop and report the holder (or wait with
/// <c>commit_wait</c>, then call this tool again).
/// </para>
/// <para>
/// Re-claiming your own live lease is always idempotent: it succeeds with the same
/// lease_id rather than reporting a conflict, whatever description is sent, so a
/// retried commit attempt is never blocked by its own slot. The heartbeat and the
/// TTL are refreshed from the current claim arguments (the agent signalling it
/// needs more time); the stored description stays as it was first claimed.
/// <c>staged_without_lease</c> is a warning, not a hard
/// error: it is true when files are staged while the caller holds no live commit
/// lease of its own.
/// </para>
/// </remarks>
[McpServerToolType]
public sealed class CommitLeaseTool
{
    /// <summary>Liveness window for a commit lease; callers heartbeat to keep it alive.</summary>
    private const int DefaultTtlSeconds = 300;

    /// <summary>Lease lifetime is clamped to this range so a typo cannot park a slot forever.</summary>
    private const int MinTtlSeconds = 60;
    private const int MaxTtlSeconds = 3600;

    /// <summary>History-based defaults are clamped to this range: never below the static default, never past an hour (the same ceiling as an explicit ttl_seconds).</summary>
    private const int MaxHistoryDefaultTtlSeconds = 3600;

    /// <summary>A p75 needs at least this many samples before it is trusted over the static default.</summary>
    private const int MinHistorySamples = 3;

    /// <summary>Path comparisons follow the host file system's case rules (mirrors JsonCommitLeaseStore).</summary>
    private static readonly StringComparison PathComparison
        = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer
        = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ICommitLeaseStore _commitLeaseStore;
    private readonly TimeProvider _timeProvider;
    private readonly string _cwd;
    private readonly ILogger<CommitLeaseTool>? _logger;

    public CommitLeaseTool(
        ICommitLeaseStore leaseStore,
        TimeProvider? timeProvider = null,
        string? cwd = null,
        ILogger<CommitLeaseTool>? logger = null)
    {
        _commitLeaseStore = leaseStore;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _cwd = Path.GetFullPath(string.IsNullOrWhiteSpace(cwd) ? Directory.GetCurrentDirectory() : cwd);
        _logger = logger;
    }

    // Parameter names below use snake_case deliberately: the MCP host passes
    // C# parameter names through to the wire schema unchanged, and the
    // commit_* tool surface is snake_case end to end.
    [McpServerTool(Name = "commit_lease"), Description("Take the commit lease on this checkout and branch before staging or committing. The conflict check is folded in: verdict 'green' and acquired: true - stage. verdict 'red' and acquired: false - do not stage; a foreign live commit lease holds the slot. verdict 'red' on an acquired lease means foreign file leases collide with your paths - stage nothing until they clear. Returns { acquired, lease_id?, since?, verdict, staged_without_lease, conflicting_file_leases? }; when acquired: false, holder info is in { holder_caller_id, since, lease_age_seconds, description }. Re-claiming your own live lease is always idempotent (succeeds with the same lease_id regardless of the description sent, refreshes the heartbeat and recalculates the lease's TTL from the current claim arguments - pass ttl_seconds for a longer retry window); the stored description is not changed by a re-claim. branch is optional and is discovered via git when omitted. The claim issues a lease_token that this session must present to commit_release to end the claim; if this session did not supply one, callers holding a lease will receive a missing_lease_token error from commit_release. Call commit_release once the commit lands - and just the same when the attempt fails. ttl_seconds sets the lease lifetime; when omitted, the default is computed from this checkout's recently-released commit leases (p75 held x2, clamped to 300-3600; explicit ttl_seconds is clamped to 60-3600).")]
    public async Task<string> LeaseAsync(
        [Description("The caller's stable identifier. Any non-blank string of at least 24 characters you choose - a slug, a UUID, or your host's session id; pass the same value on every call. If your identifier carries a date, put the date FIRST (e.g. 2026-11-15-...), never last, so plain lexical sorting matches chronological order. The format is not validated.")] string caller_id,
        [Description("Current branch of the checkout. Optional; discovered via git when omitted. Pass it to skip discovery (e.g. when git is unavailable).")] string? branch = null,
        [Description("One-line description of the planned commit. Optional, informational only.")] string? description = null,
        [Description("Paths the commit is expected to touch. Optional.")] string[]? paths = null,
        [Description("Lease lifetime in seconds. Optional; clamped to 60-3600; default 300. Use a longer window for a slow pre-commit (e.g. 900-1800).")] int? ttl_seconds = null,
        [Description("Deprecated alias for description, kept so older callers keep working; ignored when description is given.")] string? intent = null,
        CancellationToken cancellationToken = default)
    {
        if (!CommitLeaseToolHelpers.IsCallerIdPlausible(caller_id))
        {
            return CommitLeaseToolHelpers.Serialize(new CommitLeaseError { Acquired = false, Error = CommitLeaseToolHelpers.CallerIdTooShortMessage(caller_id) });
        }

        try
        {
            var caller = caller_id.Trim();
            var checkout = GitRepositoryResolver.ResolveWorkingCopyRoot(_cwd) ?? _cwd;
            var git = await GitStatusReader.TryRead(checkout, _logger, cancellationToken);
            var branchKey = string.IsNullOrWhiteSpace(branch) ? git?.CurrentBranch : branch.Trim();
            branchKey = string.IsNullOrWhiteSpace(branchKey) ? null : branchKey.Trim();

            var now = _timeProvider.GetUtcNow();
            // One read serves every leg: the store sweeps stale leases as part of
            // ListActiveAsync. The branch comparison happens in memory - file
            // leases are not meaningfully branch-scoped, and the commit-lease
            // filter needs the discovered branch anyway.
            var activeLeases = await _commitLeaseStore.ListActiveAsync(checkout, null, cancellationToken);
            var requestedPaths = NormalizeRequestedPaths(paths, checkout);

            CommitLeaseRecord? ownCommitLease = null;
            var foreignCommitLeases = new List<CommitLeaseRecord>();
            var fileConflicts = new List<CommitLeaseRecord>();
            foreach (var lease in activeLeases)
            {
                if (lease.Kind == CommitLeaseKind.Commit)
                {
                    if (!CommitLeaseToolHelpers.BranchMatches(lease.Branch, branchKey)) continue;
                    if (string.Equals(lease.CallerId, caller, StringComparison.Ordinal))
                    {
                        ownCommitLease ??= lease;
                        continue;
                    }
                    foreignCommitLeases.Add(lease);
                }
                else if (lease.Kind == CommitLeaseKind.File)
                {
                    if (string.Equals(lease.CallerId, caller, StringComparison.Ordinal)) continue;
                    if (requestedPaths.Length > 0 && FileLeaseIntersects(lease.Paths, requestedPaths, checkout))
                    {
                        fileConflicts.Add(lease);
                    }
                }
            }

            var holder = foreignCommitLeases.OrderBy(l => l.Since).FirstOrDefault();
            var conflictItems = fileConflicts.Count == 0
                ? null
                : fileConflicts
                    .OrderBy(l => l.Since)
                    .Select(l => new ConflictingFileLease
                    {
                        LeaseId = l.LeaseId,
                        HolderCallerId = l.CallerId,
                        Since = l.Since,
                        LeaseAgeSeconds = CommitLeaseToolHelpers.AgeSeconds(now, l.Since),
                        Paths = l.Paths,
                        Description = CommitLeaseToolHelpers.NormalizeDescription(l.Intent),
                    })
                    .ToArray();

            var stagedWithoutLease = (git?.HasStagedChanges ?? false) && ownCommitLease is null;
            var verdict = (holder is not null || conflictItems is not null) ? "red" : "green";

            // 128-bit token that only the claiming session ever sees. It is
            // required for release and heartbeat once the lease has it, so a
            // sibling that learned this session's caller_id (list_active, SSE,
            // dashboard, lease.json) cannot release the slot from under us.
            // The store does NOT re-issue or re-show it if a sibling reads the
            // file.
            var leaseToken = Ulid.NewUlid().ToString();
            var ttl = ttl_seconds is not null
                ? ClampTtl(ttl_seconds.Value)
                : await ComputeDefaultTtlAsync(checkout, cancellationToken);

            var candidate = new CommitLeaseRecord
            {
                LeaseId = Ulid.NewUlid().ToString(),
                CallerId = caller,
                Kind = CommitLeaseKind.Commit,
                Checkout = checkout,
                Branch = branchKey,
                Since = now,
                LastHeartbeat = now,
                TtlSeconds = ttl,
                Paths = NormalizePaths(paths),
                Intent = CommitLeaseToolHelpers.NormalizeDescription(description ?? intent),
                LeaseToken = leaseToken,
            };

            // Idempotent re-entry, decided before the store gate: a live commit
            // lease of our own anywhere in the scope is the slot; return it
            // rather than double-claim. A re-claim never fails on a description
            // difference: the stored description is left as it was claimed
            // (the simplest rule) while the slot is refreshed below. The
            // store's conflict check cannot see this scope (it is branch-scoped).
            if (ownCommitLease is not null)
            {
                // Refreshing the slot is the whole point of a re-claim during
                // a long commit: without this the slot drifts toward its TTL
                // boundary with no way back except a fresh claim after it
                // expires. The freshly computed ttl is applied too - a second
                // valid claim is the agent signalling it needs more time, so
                // the lease's TTL is recalculated in the same write.
                var refreshed = await _commitLeaseStore.HeartbeatAsync(ownCommitLease.LeaseId, caller, ownCommitLease.LeaseToken, ttl, cancellationToken);
                if (refreshed)
                {
                    return CommitLeaseToolHelpers.Serialize(new CommitLeaseSuccess
                    {
                        Acquired = true,
                        LeaseId = ownCommitLease.LeaseId,
                        LeaseToken = ownCommitLease.LeaseToken,
                        Since = ownCommitLease.Since,
                        Verdict = verdict,
                        StagedWithoutLease = stagedWithoutLease,
                        ConflictingFileLeases = conflictItems,
                    });
                }

                // The lease was swept as stale between the read and the write,
                // or its token no longer matches. Reporting the old slot as
                // acquired would hand the agent a lease that is not live, so
                // fall through to a fresh claim carrying the recalculated ttl.
                // TryLeaseAsync reports a conflict if another live lease owns
                // the seat after all.
            }

            // Foreign seat conflict — the fail-safe scope is every branch when
            // the branch is undiscoverable; the store's gate cannot express
            // that, so it is enforced here. When a branch key exists the store
            // re-checks under its gate anyway.
            if (holder is not null)
            {
                return CommitLeaseToolHelpers.Serialize(new CommitLeaseHeld
                {
                    Acquired = false,
                    Verdict = "red",
                    HolderCallerId = holder.CallerId,
                    Since = holder.Since,
                    LeaseAgeSeconds = CommitLeaseToolHelpers.AgeSeconds(now, holder.Since),
                    Description = CommitLeaseToolHelpers.NormalizeDescription(holder.Intent),
                    StagedWithoutLease = stagedWithoutLease,
                    ConflictingFileLeases = conflictItems,
                });
            }

            var existingLease = await _commitLeaseStore.TryLeaseAsync(candidate, cancellationToken);
            if (existingLease is null)
            {
                return CommitLeaseToolHelpers.Serialize(new CommitLeaseSuccess
                {
                    Acquired = true,
                    LeaseId = candidate.LeaseId,
                    LeaseToken = candidate.LeaseToken,
                    Since = now,
                    Verdict = verdict,
                    StagedWithoutLease = stagedWithoutLease,
                    ConflictingFileLeases = conflictItems,
                });
            }

            // Race with the store's gate: a foreign lease appeared between the
            // read above and the claim. Report it the same way.
            var ageSeconds = CommitLeaseToolHelpers.AgeSeconds(now, existingLease.Since);
            return CommitLeaseToolHelpers.Serialize(new CommitLeaseHeld
            {
                Acquired = false,
                Verdict = "red",
                HolderCallerId = existingLease.CallerId,
                Since = existingLease.Since,
                LeaseAgeSeconds = ageSeconds,
                Description = CommitLeaseToolHelpers.NormalizeDescription(existingLease.Intent),
                StagedWithoutLease = stagedWithoutLease,
                ConflictingFileLeases = conflictItems,
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller cancelled: propagate so the turn aborts normally.
            _logger?.LogDebug("commit_lease was cancelled by the caller (session {CallerId}).", caller_id);
            throw;
        }
        catch (Exception ex)
        {
            // The store's gate wait and its file I/O both throw; the caller gets
            // the repo's compact error shape, not an opaque host-level failure.
            _logger?.LogWarning(ex, "commit_lease failed for session {CallerId}.", caller_id);
            return CommitLeaseToolHelpers.Serialize(new CommitLeaseError { Acquired = false, Error = $"Could not take the commit lease: {ex.Message}" });
        }
    }

    private static int ClampTtl(int ttlSeconds) => Math.Clamp(ttlSeconds, MinTtlSeconds, MaxTtlSeconds);

    /// <summary>
    /// The claim-time default, drawn from what this checkout's recently-released
    /// commit leases actually held. The p75 held duration, doubled, is the
    /// "how long a typical commit takes, with headroom" estimate. Fewer than
    /// <see cref="MinHistorySamples"/> samples falls back to the static
    /// <see cref="DefaultTtlSeconds"/>; the window never drops below it and
    /// never exceeds <see cref="MaxHistoryDefaultTtlSeconds"/>.
    /// </summary>
    private async Task<int> ComputeDefaultTtlAsync(string checkout, CancellationToken ct)
    {
        IReadOnlyList<CommitLeaseRecord> released;
        try
        {
            released = await _commitLeaseStore.ListRecentlyReleasedAsync(checkout, 50, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A broken history read must not block the claim, only the calibration.
            _logger?.LogWarning(ex, "Could not read released-lease history for the TTL default on {Checkout}; using the static default.", checkout);
            return DefaultTtlSeconds;
        }

        var helds = released
            .Where(r => r.Kind == CommitLeaseKind.Commit && r.ReleasedAt is not null)
            .Select(r => Math.Max(0, (long)(r.ReleasedAt!.Value - r.Since).TotalSeconds))
            .OrderBy(seconds => seconds)
            .ToArray();
        if (helds.Length < MinHistorySamples)
        {
            return DefaultTtlSeconds;
        }

        var p75 = helds[(int)Math.Ceiling(helds.Length * 0.75) - 1];
        var candidate = p75 * 2;
        if (candidate > MaxHistoryDefaultTtlSeconds) return MaxHistoryDefaultTtlSeconds;
        if (candidate < DefaultTtlSeconds) return DefaultTtlSeconds;
        return (int)candidate;
    }

    private string[] NormalizeRequestedPaths(string[]? paths, string checkout)
    {
        if (paths is null) return [];
        return paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => NormalizeComparablePath(p, checkout))
            .Where(p => p.Length > 0)
            .Distinct(PathComparer)
            .ToArray();
    }

    private static string[]? NormalizePaths(string[]? paths)
    {
        if (paths is null) return null;
        var nonBlankPaths = paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .ToArray();
        return nonBlankPaths.Length == 0 ? null : nonBlankPaths;
    }

    private bool FileLeaseIntersects(string[]? leasePaths, string[] requestedPaths, string checkout)
    {
        if (leasePaths is null) return false;
        foreach (var leasePath in leasePaths)
        {
            if (string.IsNullOrWhiteSpace(leasePath)) continue;
            var normalized = NormalizeComparablePath(leasePath, checkout);
            if (normalized.Length == 0) continue;
            foreach (var requestedPath in requestedPaths)
            {
                if (PathsIntersect(normalized, requestedPath)) return true;
            }
        }
        return false;
    }

    private static bool PathsIntersect(string normalizedA, string normalizedB)
    {
        if (string.Equals(normalizedA, normalizedB, PathComparison)) return true;
        return normalizedA.StartsWith(normalizedB + "/", PathComparison)
            || normalizedB.StartsWith(normalizedA + "/", PathComparison);
    }

    private string NormalizeComparablePath(string path, string checkout)
    {
        var p = path.Trim().Replace('\\', '/');
        if (Path.IsPathRooted(p))
        {
            try
            {
                p = Path.GetRelativePath(checkout, p).Replace('\\', '/');
            }
            catch (ArgumentException ex)
            {
                _logger?.LogDebug(ex, "Could not relativize path {Path} against {Checkout}; comparing it as rooted.", path, checkout);
            }
            catch (NotSupportedException ex)
            {
                _logger?.LogDebug(ex, "Could not relativize path {Path} against {Checkout}; comparing it as rooted.", path, checkout);
            }
        }
        while (p.StartsWith("./", StringComparison.Ordinal))
        {
            p = p[2..];
        }
        p = p.Trim('/');
        return p;
    }

    private sealed record CommitLeaseSuccess
    {
        [JsonPropertyName("acquired")]
        public required bool Acquired { get; init; }

        [JsonPropertyName("lease_id")]
        public required string LeaseId { get; init; }

        [JsonPropertyName("lease_token")]
        public string? LeaseToken { get; init; }

        [JsonPropertyName("since")]
        public required DateTimeOffset Since { get; init; }

        [JsonPropertyName("verdict")]
        public required string Verdict { get; init; }

        [JsonPropertyName("staged_without_lease")]
        public required bool StagedWithoutLease { get; init; }

        [JsonPropertyName("conflicting_file_leases")]
        public required ConflictingFileLease[]? ConflictingFileLeases { get; init; }
    }

    private sealed record CommitLeaseHeld
    {
        [JsonPropertyName("acquired")]
        public required bool Acquired { get; init; }

        [JsonPropertyName("verdict")]
        public required string Verdict { get; init; }

        [JsonPropertyName("holder_caller_id")]
        public required string HolderCallerId { get; init; }

        [JsonPropertyName("since")]
        public required DateTimeOffset Since { get; init; }

        [JsonPropertyName("lease_age_seconds")]
        public required long LeaseAgeSeconds { get; init; }

        [JsonPropertyName("description")]
        public required string? Description { get; init; }

        [JsonPropertyName("staged_without_lease")]
        public required bool StagedWithoutLease { get; init; }

        [JsonPropertyName("conflicting_file_leases")]
        public required ConflictingFileLease[]? ConflictingFileLeases { get; init; }
    }

    private sealed record ConflictingFileLease
    {
        [JsonPropertyName("lease_id")]
        public required string LeaseId { get; init; }

        [JsonPropertyName("holder_caller_id")]
        public required string HolderCallerId { get; init; }

        [JsonPropertyName("since")]
        public required DateTimeOffset Since { get; init; }

        [JsonPropertyName("lease_age_seconds")]
        public required long LeaseAgeSeconds { get; init; }

        [JsonPropertyName("paths")]
        public required string[]? Paths { get; init; }

        [JsonPropertyName("description")]
        public required string? Description { get; init; }
    }

    private sealed record CommitLeaseError
    {
        [JsonPropertyName("acquired")]
        public required bool Acquired { get; init; }

        [JsonPropertyName("error")]
        public required string Error { get; init; }
    }
}
