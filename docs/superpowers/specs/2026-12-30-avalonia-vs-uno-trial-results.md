# Avalonia vs Uno in the browser (trial results)

Step 0 of `2026-12-29-avalonia-all-platforms-design.md`. **Decision (2026-12-30): Avalonia.**

## What was built

Two throwaway WebAssembly apps with the same three screens and invented data: a table of 5,000 rows by 8
columns, a code editor highlighting JSON and SQL, and a list-and-detail layout that stacks when narrow.
The sources are kept outside the repository.

Versions: .NET SDK 10.0.405 with the `wasm-tools` workload, Avalonia 12.2.2, `Avalonia.AvaloniaEdit`
12.0.0, `AvaloniaEdit.TextMate` 12.0.0, `Onigwrap` 1.0.11, Uno 7.0.22. Release publish, no AOT.

## Results

| Measure | Avalonia | Uno |
|---|---|---|
| first-visit download, compressed | 5.57 MB | 11.06 MB |
| second visit | served from cache | served from cache |
| clean publish | 52 s | 117 s |
| peak build memory | 2.1 GB | 2.5 GB |
| first screen, local server | about 1.4 s (1.1 s cached) | not timed |
| table scrolled by hand, regular browser | smooth | slow with the toolkit `DataGrid` |
| highlighting editor | works with XSHD | Monaco did not start |
| list and detail | works, stacks at 420 px | works with `ListView` |

A lighter `ListView` table was added to the Uno app; its scrolling was not judged before the decision.

## Findings that matter for the real client

- `AvaloniaEdit` draws nothing until its theme is included:
  `avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml`.
- The `DataGrid` package drew an empty table; the core `TableView` worked.
- A table assigned in the view model's constructor was not drawn until a click; showing it on
  `AttachedToVisualTree` fixed it.
- `TextMate` needs `Onigwrap` 1.0.11 or newer referenced by the browser head; 1.0.10 has no WebAssembly
  library. The grammar engine then tokenizes (`IGrammar.TokenizeLine`), but `AvaloniaEdit.TextMate` keeps
  the page busy for over a minute and never finishes. The web client needs its own line colorizer, which is
  not yet proven. A multithreaded WebAssembly build was not tried.
- Everything is drawn on one canvas. Browser element inspection, per-element design feedback and selector
  based UI automation see a single host element, in addition to the known limits of find, translate and
  accessibility. Uno with the Skia renderer behaves the same.
- The embedded browser used by the agent tool stalls Uno at its loader and made Avalonia scroll at about
  6 frames per second. Judge WebAssembly behaviour in a regular browser.

## Not measured

Tab memory in a regular browser, a tunneled connection, copy and paste, find, input methods and a phone
keyboard, AOT.
