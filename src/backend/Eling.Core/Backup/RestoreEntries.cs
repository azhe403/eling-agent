namespace Eling.Core.Backup;

/// <summary>
/// A same-id item whose content differs between the local store and the
/// backup. The local value wins by default - restore only reports it.
/// </summary>
public sealed record RestoreConflict(
    string Kind,
    string Id,
    string Label);

/// <summary>
/// A local-only item the backup does not contain. Only listed when a prune was
/// requested; deleting it needs the caller's explicit confirmation.
/// </summary>
public sealed record RestorePrune(
    string Kind,
    string Id,
    string Label);
