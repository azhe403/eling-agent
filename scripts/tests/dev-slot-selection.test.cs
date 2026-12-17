#:include ../lib/DevSlotSelection.cs

using DevRelay;

// Regression harness for the relay's slot choice: a build must never target a
// slot whose backend is still running (Windows locks the mapped assemblies and
// the copy fails with MSB3026/MSB3027). Run with:
//   dotnet run --file scripts/tests/dev-slot-selection.test.cs

var failures = 0;

void Check(string name, bool passed)
{
    if (passed)
    {
        Console.WriteLine($"PASS {name}");
        return;
    }

    failures++;
    Console.Error.WriteLine($"FAIL {name}");
}

Check("both slots free starts on A",
    DevSlotSelection.ChooseInitialSlot(false, false) == DevSlotSelection.SlotA);
Check("A in use picks B",
    DevSlotSelection.ChooseInitialSlot(true, false) == DevSlotSelection.SlotB);
Check("B in use keeps A",
    DevSlotSelection.ChooseInitialSlot(false, true) == DevSlotSelection.SlotA);
Check("both in use reuses A",
    DevSlotSelection.ChooseInitialSlot(true, true) == DevSlotSelection.SlotA);
Check("initial build allowed when a slot is free",
    DevSlotSelection.ShouldBuildInitialSlot(false, false)
    && DevSlotSelection.ShouldBuildInitialSlot(true, false)
    && DevSlotSelection.ShouldBuildInitialSlot(false, true));
Check("initial build refused when both slots are in use",
    !DevSlotSelection.ShouldBuildInitialSlot(true, true));
Check("in-use slot is never a build target",
    !DevSlotSelection.CanBuildInto(true));
Check("free slot is a build target",
    DevSlotSelection.CanBuildInto(false));

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} slot-selection check(s) failed");
    return 1;
}

Console.WriteLine("slot selection: all checks passed");
return 0;
