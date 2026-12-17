namespace DevRelay;

/// <summary>
/// Which dev build slot a relay generation may use.
/// </summary>
/// <remarks>
/// The relay alternates slots so a rebuild never overwrites the binary of the
/// backend it is about to replace. The initial startup needs the same rule:
/// a backend from an earlier relay generation (or a second relay) can still be
/// running from one slot, and building into that slot fails with MSB3026/MSB3027
/// because Windows locks the running image. Pure so it can be tested without
/// spawning processes or touching disk.
/// </remarks>
internal static class DevSlotSelection
{
    public const string SlotA = "a";
    public const string SlotB = "b";

    /// <summary>
    /// Chooses the startup slot. Slot A is preferred; when its binary is in use
    /// and B is free, B is chosen so no build writes into a live slot. When both
    /// are in use, A is reused and nothing is built (see
    /// <see cref="ShouldBuildInitialSlot"/>).
    /// </summary>
    public static string ChooseInitialSlot(bool slotAInUse, bool slotBInUse)
    {
        if (!slotAInUse) return SlotA;
        if (!slotBInUse) return SlotB;
        return SlotA;
    }

    /// <summary>
    /// Whether an initial build is safe: never when both slots are held by a
    /// running backend. One free slot is enough - the build goes there.
    /// </summary>
    public static bool ShouldBuildInitialSlot(bool slotAInUse, bool slotBInUse)
        => !(slotAInUse && slotBInUse);

    /// <summary>
    /// Whether a build may target a slot: never while its backend is running,
    /// because the copy of the assemblies would be locked.
    /// </summary>
    public static bool CanBuildInto(bool slotInUse) => !slotInUse;
}
