#:include ../lib/DevRetryBackoff.cs
#:include ../lib/DevSlotMarkers.cs
#:include ../lib/DevRelayLeaderLock.cs

using DevRelay;
using System.Linq;

// Regression harness for relay supervision: retry backoff, a single leader
// lock, and serving markers that keep builds off a live slot. Run with:
//   dotnet run --file scripts/tests/dev-relay-supervision.test.cs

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

Check("no failures means no delay", DevRetryBackoff.Delay(0) == TimeSpan.Zero);
Check("first retry waits 5 s", DevRetryBackoff.Delay(1) == TimeSpan.FromSeconds(5));
Check("second retry waits 10 s", DevRetryBackoff.Delay(2) == TimeSpan.FromSeconds(10));
Check("backoff is capped at 5 min", DevRetryBackoff.Delay(7) == TimeSpan.FromMinutes(5));
Check("backoff stays capped for long outages", DevRetryBackoff.Delay(1000) == TimeSpan.FromMinutes(5));
Check("logs failures 1, 2, 4, 8", new[] { 1, 2, 4, 8 }.All(DevRetryBackoff.ShouldLog));
Check("skips logging between powers of two", new[] { 0, 3, 5, 6, 7 }.All(n => !DevRetryBackoff.ShouldLog(n)));

// Kept inside the repo: the harness must not write to /tmp.
var root = Directory.GetCurrentDirectory();
var leaderPath = Path.Combine(root, ".bin-dev-relay-test.leader");
var slotDir = Path.Combine(root, ".bin-dev-relay-test-slot");

var first = DevRelayLeaderLock.TryAcquire(leaderPath);
Check("first relay becomes leader", first != null);
var second = DevRelayLeaderLock.TryAcquire(leaderPath);
Check("second relay is refused while the first holds the lock", second == null);
first?.Dispose();
var third = DevRelayLeaderLock.TryAcquire(leaderPath);
Check("lock is free again after the leader releases it", third != null);
third?.Dispose();

Directory.CreateDirectory(slotDir);
DevSlotMarkers.Mark(slotDir, Environment.ProcessId);
Check("marker of a live pid marks the slot serving", DevSlotMarkers.IsServing(slotDir));
DevSlotMarkers.Unmark(slotDir, Environment.ProcessId);
Check("unmarked slot is free", !DevSlotMarkers.IsServing(slotDir));

DevSlotMarkers.Mark(slotDir, 999_999_999);
Check("marker of a dead pid does not mark the slot", !DevSlotMarkers.IsServing(slotDir));
Check("dead-pid marker is removed on read", Directory.EnumerateFiles(slotDir, ".serving-*").Count() == 0);

if (File.Exists(leaderPath)) File.Delete(leaderPath);
if (Directory.Exists(slotDir)) Directory.Delete(slotDir, recursive: true);

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} check(s) failed.");
    return 1;
}

Console.WriteLine("All relay supervision checks passed.");
return 0;
