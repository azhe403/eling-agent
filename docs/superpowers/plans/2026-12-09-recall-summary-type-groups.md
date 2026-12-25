# Recall Summary Type Groups Implementation Plan

> Closed 2026-12-24: shipped with a different design, so the steps below were not followed. See "Changes during implementation" in the spec.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `recallSummary` carries its digest paragraphs grouped per memory type (`typeGroups`), for both the heuristic and the judge digest, and the standing baseline is excluded from the overflow.

**Architecture:** `MemorySummaryGroup` becomes the shared typed shape; `RecallSummaryFallback` groups overflow memories by `MemoryType` in a fixed order, `RecallSummaryPrompt` asks the judge for type-headed sections parsed into the same groups, `RecallSummaryDto` replaces `paragraphs` with `typeGroups`, and `RecallService` drops overflow ids already surfaced in `standingMemories`.

**Tech Stack:** .NET (C#), xUnit, System.Text.Json.

**Spec:** docs/superpowers/specs/2026-12-09-recall-summary-type-groups-design.md

## Global Constraints

- Every artifact in this repo is English: code, comments, test names, docs, commit messages. Chat stays Indonesian.
- JSON field names are camelCase and explicit via `[JsonPropertyName]` on every DTO property.
- Every catch block logs; no silent swallow.
- Run targeted tests only — the full backend suite takes ~16-17 minutes:
  - `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~Recall"`
  - `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~RecallServiceChainTests"`
- Pre-commit enforces one layer per commit. `src/backend/*`, `tests/Eling.Core.Tests/*` and `tests/Eling.Backend.Tests/*` are all the **backend** layer; `docs/` and `CHANGELOG.md` join any layer. Never use `--no-verify` / `SKIP_HOOK`.
- This checkout is shared with sibling sessions: take the Eling commit lease (`commit_lease`) before the first `git add` of each commit and release it (`commit_release`) once the commit lands or fails.
- No cap on digest items, paragraphs or fragment length (existing contract, keep it).

## Review Focus

1. Judge answer with preamble text before the first type header → the whole answer is discarded and the heuristic digest is used with a note.
2. An unknown bracketed line (e.g. `[Foo]`) inside a section → stays body text, never becomes a group.
3. Duplicate type sections in a judge answer → merged into one group, paragraph order preserved.
4. A type header with no paragraphs → no empty group is emitted.
5. Overflow where the standing baseline already carries the matches → overflow shrinks, and recall + standing + overflow together still contain every hit exactly once.

---

### Task 1: `typeGroups` in the recall summary (heuristic + judge)

**Files:**
- Create: `src/backend/Eling.Core/Memory/MemorySummaryGroup.cs`
- Modify: `src/backend/Eling.Core/Memory/MemorySummary.cs`
- Modify: `src/backend/Eling.Backend/Judging/RecallSummaryFallback.cs`
- Modify: `src/backend/Eling.Backend/Judging/RecallSummaryPrompt.cs`
- Modify: `src/backend/Eling.Backend/Judging/ProviderSemanticJudge.cs` (`SummarizeAsync` only)
- Modify: `src/backend/Eling.Backend/Dtos/RecallSummaryDto.cs`
- Create: `src/backend/Eling.Backend/Dtos/RecallSummaryTypeGroupDto.cs`
- Modify: `src/backend/Eling.Backend/Mcp/Tools/RecallTool.cs` (`BuildRecallSummaryAsync` and the `recall` `Description`)
- Test: `tests/Eling.Backend.Tests/RecallSummaryFallbackTests.cs`
- Test: `tests/Eling.Backend.Tests/RecallSummaryPromptTests.cs`
- Test: `tests/Eling.Backend.Tests/RecallToolOverflowSummaryTests.cs`
- Docs: `docs/recall-architecture.md` §6, `docs/semantic-judge-architecture.md` §6, `CHANGELOG.md`

**Interfaces:**
- Consumes: `RecallHit.Memory` (`Eling.Core.Memory.Memory`), `MemoryType`, `ISemanticSummarizer.SummarizeAsync`.
- Produces:
  - `public sealed record MemorySummaryGroup(MemoryType Type, IReadOnlyList<string> Paragraphs);`
  - `public sealed record MemorySummary(IReadOnlyList<MemorySummaryGroup> Groups, string Source);`
  - `public static IReadOnlyList<MemorySummaryGroup> RecallSummaryFallback.BuildGroups(IReadOnlyCollection<Memory> items)`
  - `public static IReadOnlyList<MemorySummaryGroup> RecallSummaryPrompt.Parse(string? raw)`
  - `public sealed class RecallSummaryTypeGroupDto { string Type; int Count; IReadOnlyCollection<string> Paragraphs; }`
  - `RecallSummaryDto.TypeGroups : IReadOnlyCollection<RecallSummaryTypeGroupDto>`

- [ ] **Step 1: Write the failing fallback group tests**

Replace the four `Build` tests in `tests/Eling.Backend.Tests/RecallSummaryFallbackTests.cs` with:

```csharp
[Fact]
public void BuildGroups_GroupsByType_InFixedOrder()
{
    var items = new List<Memory>
    {
        new(MemoryType.Fact, "fact one"),
        new(MemoryType.Lesson, "lesson one"),
        new(MemoryType.Preference, "prefer stable releases"),
        new(MemoryType.Fact, "fact two"),
    };

    var groups = RecallSummaryFallback.BuildGroups(items);

    Assert.Equal([MemoryType.Preference, MemoryType.Lesson, MemoryType.Fact], groups.Select(g => g.Type));
    var fact = groups.Single(g => g.Type == MemoryType.Fact);
    var single = Assert.Single(fact.Paragraphs);
    Assert.Contains("[Fact] fact one", single);
    Assert.Contains("[Fact] fact two", single);
}

[Fact]
public void BuildGroups_ChunksThreeFragmentsPerParagraph_WithinAType()
{
    var items = Enumerable.Range(0, 7).Select(i => new Memory(MemoryType.Fact, $"fact {i}")).ToList();

    var groups = RecallSummaryFallback.BuildGroups(items);

    var fact = Assert.Single(groups);
    Assert.Equal(MemoryType.Fact, fact.Type);
    Assert.Equal(3, fact.Paragraphs.Count);
    Assert.Contains(fact.Paragraphs, p => p.Contains("fact 6", StringComparison.Ordinal));
}

[Fact]
public void BuildGroups_LongContent_IsNotClipped()
{
    var content = new string('y', 500);

    var groups = RecallSummaryFallback.BuildGroups([new Memory(MemoryType.Fact, content)]);

    var fact = Assert.Single(groups);
    var single = Assert.Single(fact.Paragraphs);
    Assert.EndsWith(content, single, StringComparison.Ordinal);
}

[Fact]
public void BuildGroups_Empty_ReturnsEmpty()
{
    Assert.Empty(RecallSummaryFallback.BuildGroups([]));
}
```

- [ ] **Step 2: Run the fallback tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~RecallSummaryFallbackTests"`
Expected: build FAILS with `CS0117: 'RecallSummaryFallback' does not contain a definition for 'BuildGroups'`.

- [ ] **Step 3: Implement `MemorySummaryGroup` and `RecallSummaryFallback.BuildGroups`**

`src/backend/Eling.Core/Memory/MemorySummaryGroup.cs`:

```csharp
namespace Eling.Core.Memory;

/// <summary>
/// One memory type's slice of a recall summary: every digest paragraph that
/// covers memories of <see cref="Type"/>, so a consumer can read or skip a
/// whole category without scanning mixed prose.
/// </summary>
public sealed record MemorySummaryGroup(
    MemoryType Type,
    IReadOnlyList<string> Paragraphs);
```

In `RecallSummaryFallback`: keep `ItemsPerParagraph = 3`, add a fixed order
`[Preference, Decision, Lesson, Fact, Note]` (any other type sorts after it, in enum order),
group `items` by `Type`, order the groups by that index, keep the incoming order inside a
group, build `$"[{m.Type}] {m.Content.Trim()}"` fragments and chunk them three per paragraph.
For now `Build` delegates so existing callers keep working:
`public static IReadOnlyList<string> Build(IReadOnlyCollection<Memory> items) => BuildGroups(items).SelectMany(g => g.Paragraphs).ToList();`

- [ ] **Step 4: Run the fallback tests to verify they pass**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~RecallSummaryFallbackTests"`
Expected: PASS, 4/4.

- [ ] **Step 5: Write the failing prompt typed-section tests**

In `tests/Eling.Backend.Tests/RecallSummaryPromptTests.cs`, prefix the inputs of `Parse_SplitsParagraphsOnBlankLines`, `Parse_ReturnsAllParagraphs` and `Parse_LongParagraph_IsNotClipped` with a `[Fact]\n` header (the blank-line splitting expectations stay), and add:

```csharp
[Fact]
public void Parse_TypedSections_GroupsParagraphsPerType()
{
    var raw = "[Preference]\nprefer stable releases.\n\n[Fact]\nfact one.\n\nfact two.";

    var groups = RecallSummaryPrompt.Parse(raw);

    Assert.Equal([MemoryType.Preference, MemoryType.Fact], groups.Select(g => g.Type));
    Assert.Equal(["prefer stable releases."], groups[0].Paragraphs);
    Assert.Equal(["fact one.", "fact two."], groups[1].Paragraphs);
}

[Fact]
public void Parse_TextBeforeFirstHeader_ReturnsEmpty()
{
    Assert.Empty(RecallSummaryPrompt.Parse("Here is a summary:\n\n[Fact]\nfact one."));
}

[Fact]
public void Parse_MergesDuplicateTypeSections()
{
    var groups = RecallSummaryPrompt.Parse("[Fact]\nfact one.\n\n[Fact]\nfact two.");

    var fact = Assert.Single(groups);
    Assert.Equal(["fact one.", "fact two."], fact.Paragraphs);
}

[Fact]
public void Parse_UnknownBracketLine_StaysInCurrentSection()
{
    var groups = RecallSummaryPrompt.Parse("[Fact]\n[Foo] is not a type.\nfact one.");

    var fact = Assert.Single(groups);
    Assert.Contains("[Foo] is not a type.", fact.Paragraphs[0]);
}

[Fact]
public void Parse_EmptySection_IsOmitted()
{
    var groups = RecallSummaryPrompt.Parse("[Preference]\n\n[Fact]\nfact one.");

    var fact = Assert.Single(groups);
    Assert.Equal(MemoryType.Fact, fact.Type);
}
```

- [ ] **Step 6: Run the prompt tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~RecallSummaryPromptTests"`
Expected: build FAILS because `Parse` returns `IReadOnlyList<string>` and the tests read `g.Type` / `g.Paragraphs`.

- [ ] **Step 7: Implement the typed prompt contract**

In `RecallSummaryPrompt.SystemInstructions`, keep the existing summary rules and add: group records by their type; begin each section with a line containing only the type in square brackets, e.g. `[Preference]`; write that section's paragraphs after it, separated by blank lines; use only types that occur in the records; no preamble.

Change the signature to `public static IReadOnlyList<MemorySummaryGroup> Parse(string? raw)`:
scan lines after normalizing CRLF; a line is a header only when it is exactly `[Name]`, `Name`
parses as a defined `MemoryType` (case-insensitive, never a numeric string) and contains no
inner `]`; text before the first header makes the whole answer unusable (`[]`); a blank line
flushes the current paragraph; paragraphs are grouped under the current header, duplicate
sections append to the same group (first-seen order), and a header with no paragraphs emits
nothing; a non-header line stays body text.

- [ ] **Step 8: Run the prompt tests to verify they pass**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~RecallSummaryPromptTests"`
Expected: PASS.

- [ ] **Step 9: Propagate the contract (summary record, provider, DTO, tool)**

- `MemorySummary.cs` → `public sealed record MemorySummary(IReadOnlyList<MemorySummaryGroup> Groups, string Source);`
- `ProviderSemanticJudge.SummarizeAsync`: `var groups = RecallSummaryPrompt.Parse(text);`; when empty, keep the existing warning and return `new MemorySummary([], "judge")`; when non-empty, log the group count instead of the paragraph count and return `new MemorySummary(groups, "judge")`.
- `src/backend/Eling.Backend/Dtos/RecallSummaryTypeGroupDto.cs`:

```csharp
using System.Text.Json.Serialization;

namespace Eling.Backend.Dtos;

/// <summary>One memory type's slice of the overflow digest.</summary>
public sealed class RecallSummaryTypeGroupDto
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("paragraphs")]
    public IReadOnlyCollection<string> Paragraphs { get; set; } = [];
}
```

- `RecallSummaryDto`: delete `Paragraphs`, add
  `[JsonPropertyName("typeGroups")] public IReadOnlyCollection<RecallSummaryTypeGroupDto> TypeGroups { get; set; } = [];`
- `RecallTool.BuildRecallSummaryAsync`: seed `TypeGroups` from `RecallSummaryFallback.BuildGroups(items)`, and on a usable judge answer replace it with `digest.Groups`. Map both through one helper:

```csharp
private static IReadOnlyCollection<RecallSummaryTypeGroupDto> ToTypeGroupDtos(
    IReadOnlyList<MemorySummaryGroup> groups,
    IReadOnlyList<Memory> items)
    => groups
        .Select(g => new RecallSummaryTypeGroupDto
        {
            Type = g.Type.ToString(),
            Count = items.Count(m => m.Type == g.Type),
            Paragraphs = g.Paragraphs
        })
        .ToList();
```

- In the `recall` `Description`, replace the `recallSummary` sentence with: "When topic recall returns more than `recallLimit` items, the response also carries `recallSummary` - a digest of the overflowing items grouped per memory type in `typeGroups` (each group has `type`, `count`, `paragraphs`); pass `summarizeOverflow: false` to skip it, and read `source` to tell a judge-written digest ('judge') from a deterministic one ('heuristic')."
- `RecallSummaryFallback`: delete `Build`.
- `tests/Eling.Backend.Tests/RecallToolOverflowSummaryTests.cs`:
  - judge stub → `new StubSummarizer(new MemorySummary([new MemorySummaryGroup(MemoryType.Fact, ["digest paragraph one", "digest paragraph two"])], "judge"))`, and assert
    `var group = Assert.Single(response.RecallSummary!.TypeGroups); Assert.Equal("Fact", group.Type); Assert.Equal(12, group.Count); Assert.Equal(2, group.Paragraphs.Count);`
  - the throwing test asserts `Assert.NotEmpty(response.RecallSummary!.TypeGroups);` instead of `Paragraphs`.
  - add:

```csharp
[Fact]
public async Task Recall_Heuristic_MixedOverflow_GroupsPerTypeInFixedOrder()
{
    var overflow = new List<RecallHit>
    {
        new(new Memory(MemoryType.Fact, "fact one"), ["porter"], 1.0, 0.0, "or-fallback"),
        new(new Memory(MemoryType.Preference, "prefer stable releases"), ["porter"], 1.0, 0.0, "or-fallback"),
        new(new Memory(MemoryType.Fact, "fact two"), ["porter"], 1.0, 0.0, "or-fallback"),
    };
    var result = new RecallResult([], [], [], new RecallStats(0, 0, 0, 0, 0), null, overflow);
    var tool = new RecallTool(new OverflowRecallService(result), cwd: _root);

    var response = await tool.RecallAsync(new RecallContextInput { Topics = ["any"] }, recallLimit: 10);

    var groups = response.RecallSummary!.TypeGroups.ToList();
    Assert.Equal(["Preference", "Fact"], groups.Select(g => g.Type));
    Assert.Equal(1, groups[0].Count);
    Assert.Equal(2, groups[1].Count);
}
```

- [ ] **Step 10: Run the recall test filters and a full solution build**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~Recall"`
Run: `dotnet build Eling.slnx`
Expected: all recall tests PASS; build 0 errors (catches any other `MemorySummary` consumer).

- [ ] **Step 11: Update the living docs**

- `docs/recall-architecture.md` §6: replace the `paragraphs` contract with `typeGroups` (`type`, `count`, `paragraphs`), the fixed order, and the judge section format.
- `docs/semantic-judge-architecture.md` §6 table: the recall-summary Output row becomes "type-headed sections → typed paragraph groups".
- `CHANGELOG.md` under Unreleased → Changed: one entry describing `recallSummary.typeGroups`.

- [ ] **Step 12: Commit**

```bash
git add src/backend/Eling.Core/Memory/MemorySummaryGroup.cs src/backend/Eling.Core/Memory/MemorySummary.cs src/backend/Eling.Backend/Judging/RecallSummaryFallback.cs src/backend/Eling.Backend/Judging/RecallSummaryPrompt.cs src/backend/Eling.Backend/Judging/ProviderSemanticJudge.cs src/backend/Eling.Backend/Dtos/RecallSummaryDto.cs src/backend/Eling.Backend/Dtos/RecallSummaryTypeGroupDto.cs src/backend/Eling.Backend/Mcp/Tools/RecallTool.cs tests/Eling.Backend.Tests/RecallSummaryFallbackTests.cs tests/Eling.Backend.Tests/RecallSummaryPromptTests.cs tests/Eling.Backend.Tests/RecallToolOverflowSummaryTests.cs docs/recall-architecture.md docs/semantic-judge-architecture.md CHANGELOG.md
git commit -m "feat(recall): group recallSummary paragraphs per memory type"
```

---

### Task 2: Exclude the standing baseline from the overflow

**Files:**
- Modify: `src/backend/Eling.Core/Recall/RecallService.cs` (after `BuildStandingBaseline` is called)
- Test: `tests/Eling.Core.Tests/RecallServiceChainTests.cs`
- Docs: `docs/recall-architecture.md` §6, `CHANGELOG.md`

**Interfaces:**
- Consumes: `BuildStandingBaseline(activeMemories, currentRoot, recall)` returning `IReadOnlyList<RecallHit>`; the `overflow` list.
- Produces: no new API. `RecallResult.OverflowMemories` no longer repeats ids present in `StandingMemories`.

- [ ] **Step 1: Write the failing test**

Add to `tests/Eling.Core.Tests/RecallServiceChainTests.cs`:

```csharp
[Fact]
public async Task Recall_Overflow_ExcludesIdsAlreadyInStandingBaseline()
{
    var (scoped, child, _, _) = Build();
    for (var i = 0; i < 8; i++)
    {
        await child.SaveAsync(new Memory(MemoryType.Preference, $"topic pref {i}"));
    }

    var service = new RecallService(scoped, new EmptyIntentionStorage());
    var result = await service.RecallAsync(new RecallContext(["topic"], null, null), recallLimit: 2);

    Assert.Equal(2, result.RecallMemories.Count);
    Assert.NotNull(result.StandingMemories);
    Assert.Equal(5, result.StandingMemories!.Count);
    var standingIds = result.StandingMemories.Select(h => h.Memory.Id).ToHashSet();
    var overflow = Assert.Single(result.OverflowMemories!);
    Assert.DoesNotContain(overflow.Memory.Id, standingIds);

    var surfaced = result.RecallMemories.Select(h => h.Memory.Id)
        .Concat(standingIds)
        .Concat(result.OverflowMemories!.Select(h => h.Memory.Id))
        .ToList();
    Assert.Equal(8, surfaced.Distinct().Count());
}
```

- [ ] **Step 2: Run it to verify it fails**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~RecallServiceChainTests"`
Expected: FAIL at `Assert.Single(result.OverflowMemories!)` — 6 overflow hits before the fix.

- [ ] **Step 3: Implement the exclusion**

In `RecallService.RecallAsync`, immediately after `var standing = BuildStandingBaseline(activeMemories, currentRoot, recall);`:

```csharp
// The standing baseline already carries these memories in full; repeating
// them in the overflow digest would put the same record twice in one payload.
if (overflow.Count > 0 && standing.Count > 0)
{
    var standingIds = standing.Select(h => h.Memory.Id).ToHashSet();
    overflow.RemoveAll(h => standingIds.Contains(h.Memory.Id));
}
```

- [ ] **Step 4: Run it to verify it passes**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~RecallServiceChainTests"`
Expected: PASS.

- [ ] **Step 5: Update docs and the spec if anything diverged**

Add one sentence to `docs/recall-architecture.md` §6 that standing ids are excluded from the overflow; add the `CHANGELOG.md` entry; if the implementation diverged from `docs/superpowers/specs/2026-12-09-recall-summary-type-groups-design.md`, update the spec before finishing.

- [ ] **Step 6: Commit**

```bash
git add src/backend/Eling.Core/Recall/RecallService.cs tests/Eling.Core.Tests/RecallServiceChainTests.cs docs/recall-architecture.md CHANGELOG.md
git commit -m "fix(recall): exclude standing baseline memories from the overflow digest"
```
