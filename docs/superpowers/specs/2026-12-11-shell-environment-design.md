# Shell Environment Design

**Date:** 2026-12-11
**Status:** Approved short design (user chose option C: both shell tools)

## Intent

`shell_execute` and `shell_job_start` accept only `command` and `workingDirectory`, so callers must inject environment variables inside the command string (`set "X=Y" && ...` on cmd, `$env:X="Y"; ...` on PowerShell). That is fragile across shells and invisible in the job record. Give both tools a first-class optional `environment` input, and let a restarted job keep the environment it was started with.

## Goals

- Optional `environment` object (name to value) on `shell_execute` and `shell_job_start`, merged over the inherited process environment (override and add, never replace the whole block).
- Validate names and values; refuse with `invalid_argument` naming the variable, never echoing its value.
- Never return environment values in any MCP answer, REST answer or log line.
- A job started with `environment` keeps it across `POST /api/shell/jobs/{id}/restart`.
- No change to the shell sandbox, the `ShellGuard` gates, or the registry schema.

## Non-goals

- Removing inherited variables (a null value in the map). Not offered; a caller who needs it can `unset` inside the command.
- Editing a job's environment after it started.
- A dashboard form for environment values.
- `ShellConfig` changes or a new persisted store.
- Exposing environment names in list/get responses (not asked; keeps the response contract unchanged).

## Design

### API shape

`shell_job_start` also gains a required `description` (one sentence on what the job is for), matching `shell_execute`; it is written to the start log line. Both MCP tools gain:

```csharp
[Description("Environment variables for the command, merged over the inherited environment. Names must match [A-Za-z_][A-Za-z0-9_]*; values are never echoed back.")]
IReadOnlyDictionary<string, string>? environment = null
```

The wire shape is a JSON object, for example `{ "ASPNETCORE_ENVIRONMENT": "Development" }`.

### Validation

A small helper `ShellEnvironment.Validate(IReadOnlyDictionary<string, string>?)` in `Eling.Backend.Shell`, returning a named record (`Ok`, `Error`, `Variables`) - no tuples, per repo convention. Rules:

- Name: `^[A-Za-z_][A-Za-z0-9_]*$`, at most 64 characters.
- Value: no NUL character, at most 8 KiB.
- At most 64 entries and 32 KiB in total.

Messages name the offending variable (`environment variable 'X' has an invalid name`) and never include the value. Both tools validate after `ShellGuard.Validate`, so the gate order (blank command, `shell_disabled`, guardrail, blocked pattern, directory) is unchanged; an environment failure answers `invalid_argument` through `ShellGuard.ErrorEnvelope`.

### `shell_execute`

`RunAsync` receives the validated map and passes it with `Cli.Wrap(...).WithEnvironmentVariables(map)` when it is non-empty. Pipes, timeout and the response shape stay as they are; the response does not echo the environment.

### `shell_job_start` and restart

`ShellJobLauncher.Start(command, directory, environment)` applies the map to the launched `cmd`/`sh` process, so the whole detached tree inherits it. The environment file is a sidecar in the job directory:

- Written after a successful launch as `<id>.env.json` (indented JSON, per the persisted-JSON convention), by the launcher.
- Read by `POST /api/shell/jobs/{id}/restart` and passed back to `Start`. A missing sidecar means no extra environment (old jobs keep working).
- Deleted with the job's other files by `DeleteFiles`, so `Forget` and retention remove it too.
- `registry.json` and `ShellJobRecord` are unchanged.

Why a sidecar instead of a field on `ShellJobRecord`: a record field would be serialized by every answer that returns the record (`GET /api/shell/jobs`, `shell_job_list`, stop and restart responses), so each current and future endpoint would have to remember to strip it. Values may be secrets; a file that no response type reads cannot leak by omission.

### Tag

`shell_job_start` also accepts an optional `tag`: a free label stored on `ShellJobRecord.Tag` and shown in the Shell Jobs list (and matched by the job search). It is trimmed, at most 64 characters, with no control characters; a blank tag is stored as null. A restart carries the old job's tag to the new record. Unlike environment values, a tag is meant to be visible, so it is returned in answers; it must never hold a secret.

### Logging

Log the variable names only (Debug), never values. The launcher's existing warning logs the command and pid, not the environment.

## Verification

- `ShellEnvironment` validation tests (bad name, NUL, caps).
- `shell_execute` with `environment` shows the value in standard output (`echo %VAR%` on Windows, `echo $VAR` on POSIX).
- `shell_job_start` with `environment`: the job log shows the value; restart reuses it; `Forget` deletes `<id>.env.json`; list/get/stop answers do not contain the value.
- `dotnet test` filtered to `Shell`, then the `ShellJobEndpointTests` suite.
- No frontend change.
