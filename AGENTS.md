# Eling Agent Workspace Instructions

## Dev Servers
- Backend dev (`eling_dev`) → **4417**; Frontend → **4427** (proxy `/api/*` → 4417).
- When the frontend dev server is running on **4427**, NEVER run `pnpm build` or `next build` to verify changes — it overwrites `.next/` and deadlocks Turbopack on Windows. Use `pnpm --filter eling-dashboard exec tsc --noEmit` for type checking instead.
- When backend is running under `dotnet watch`, do not kill it to verify; build to a separate output directory.

## Environment Setup
- `pwsh` (PowerShell 7) is required by the repo scripts and the git hooks. If it is missing from PATH, ask the user for confirmation first and install it with `dotnet tool install --global PowerShell` only after an explicit yes — never auto-install.
- On Windows, git's MINGW sh cannot resolve the `pwsh.cmd` shim: for hook runs, prepend the folder holding the real `pwsh.exe` (inside the .NET tools store) to PATH.
- Temporary `ELING_OUTPUT_ROOT` folders and scratch caches must be removed when the task is verified.
- Stale repo-root `.bin-*` folders are reclaimed by `scripts/clean-bin.sh`, which `.husky/post-commit` runs after each commit; run it by hand with `sh scripts/clean-bin.sh`.

## Install from URL
- When the user prompts `install <github-url>` (e.g. install https://github.com/azhe403/eling-agent), do NOT clone the repo for exploration. Run the one-line installer for the current OS from README/INSTALL.md (stable first, pre-release fallback). Clone only when the user explicitly asks to build from source or contribute.

## Weekly NuGet Check (every prompt)
- Recall the NuGet check memory from Eling at the start of every session (`recall`, topic: nuget weekly check). If its "LAST RUN" is **7+ days old** (or absent), the check is due: run BOTH `dotnet list package --outdated --include-prerelease` and `dotnet list package --outdated`, then update "LAST RUN" in the memory.
- Bump scope is **patch + minor only, stable releases, same major**. Skip major bumps, RCs, and CI/dev builds.
