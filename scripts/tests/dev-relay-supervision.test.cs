#:include ../lib/DevRetryBackoff.cs
#:include ../lib/DevSlotMarkers.cs
#:include ../lib/DevRelayLeaderLock.cs
#:include ../lib/DevSlotPool.cs
#:include ../lib/DevChildRole.cs

using DevRelay;
using System.Linq;

// Regression harness for relay supervision: retry backoff, a single leader
// lock, serving markers, slot choice, and three relays sharing the slots. Run with:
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

// Three relays: one leader and two followers. Children run from slots a and b;
// the leader's child is the only one on 4417.
Check("pool has eight slots a..h", DevSlotPool.Names.Count == 8 && DevSlotPool.Names[0] == "a" && DevSlotPool.Names[7] == "h");

var t0 = DateTime.UtcNow;
var stamps = new Dictionary<string, DateTime> { ["a"] = t0, ["b"] = t0.AddMinutes(1) };
bool HasBuild(string name) => stamps.ContainsKey(name);
DateTime BuiltAt(string name) => stamps[name];

Check("newest build is the slot with the latest stamp", DevSlotPool.Newest(DevSlotPool.Names, HasBuild, BuiltAt) == "b");
Check("no build means no newest slot", DevSlotPool.Newest(DevSlotPool.Names, _ => false, BuiltAt) == null);

var usedByChildren = new HashSet<string> { "a", "b" };
bool InUse(string name) => usedByChildren.Contains(name);
var leaderTarget = DevSlotPool.BuildTarget(DevSlotPool.Names, "b", InUse);
Check("leader builds into a free slot while children run a and b", leaderTarget == "c");
Check("build never targets a slot a live backend runs from", DevSlotPool.BuildTarget(DevSlotPool.Names, "b", n => n == "a") != "a");

stamps[leaderTarget!] = t0.AddMinutes(2);
Check("finished build becomes the newest slot", DevSlotPool.Newest(DevSlotPool.Names, HasBuild, BuiltAt) == "c");
Check("leader child on b moves to the new build", DevChildRole.NeedsReplacement("b", "c", childIsLeader: true, isLeader: true));
Check("follower child on a moves to the new build", DevChildRole.NeedsReplacement("a", "c", childIsLeader: false, isLeader: false));
Check("follower child on b moves to the new build", DevChildRole.NeedsReplacement("b", "c", childIsLeader: false, isLeader: false));
Check("child already on the newest build stays", !DevChildRole.NeedsReplacement("c", "c", childIsLeader: true, isLeader: true));
Check("no newest build means nothing to move to", !DevChildRole.NeedsReplacement("a", null, childIsLeader: false, isLeader: true));

usedByChildren = new HashSet<string> { "c" };
Check("stale slots are reclaimed once every child moved", DevSlotPool.BuildTarget(DevSlotPool.Names, "c", InUse) == "a");

Check("only the leader's child binds 4417", DevChildRole.DashboardPort(leader: true, configured: null) == "4417");
Check("a follower's child never binds the configured port", DevChildRole.DashboardPort(leader: false, configured: "4417") == null);
Check("the leader keeps a configured dashboard port", DevChildRole.DashboardPort(leader: true, configured: "4500") == "4500");
Check("only the leader's child runs the dev server", DevChildRole.WatchDashboard(leader: true, configured: "1") == "1"
    && DevChildRole.WatchDashboard(leader: false, configured: "1") == "0");
Check("a relay that wins the lock moves its child onto 4417", DevChildRole.NeedsReplacement("c", "c", childIsLeader: false, isLeader: true));

var allBusy = new HashSet<string>(DevSlotPool.Names);
Check("a full pool gives no build target, so the wait is explicit", DevSlotPool.BuildTarget(DevSlotPool.Names, "a", allBusy.Contains) == null);

if (File.Exists(leaderPath)) File.Delete(leaderPath);
if (Directory.Exists(slotDir)) Directory.Delete(slotDir, recursive: true);

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} check(s) failed.");
    return 1;
}

Console.WriteLine("All relay supervision checks passed.");
return 0;
