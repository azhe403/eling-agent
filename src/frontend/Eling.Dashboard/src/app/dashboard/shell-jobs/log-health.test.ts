import { describe, expect, it } from "vitest"

import { detectLogHealth } from "./log-health"

describe("detectLogHealth", () => {
  it("flags a dotnet watch build that is waiting for a fix", () => {
    const health = detectLogHealth([
      "dotnet watch 🔨 Building src/backend/Eling.Backend...",
      "Program.cs(3,15): error CS0246: The type or namespace name 'Foo' could not be found",
      "Build FAILED.",
      "    3 Error(s)",
      "",
      "dotnet watch ⚠ Fix the error to continue or press Ctrl+C to exit",
    ])

    expect(health).not.toBeNull()
    expect(health!.kind).toBe("build-error")
    expect(health!.label).toBe("log: build error")
    expect(health!.summary).toContain("Fix the error")
  })

  it("flags a compiler error line even without the watch banner", () => {
    const health = detectLogHealth(["Starting build", "Auth.cs(10,5): error CS0103: name 'x' does not exist"])

    expect(health!.kind).toBe("build-error")
  })

  it("flags an unhandled exception", () => {
    const health = detectLogHealth([
      "info: Eling.Backend started",
      "Unhandled exception. System.InvalidOperationException: boom",
    ])

    expect(health!.kind).toBe("exception")
    expect(health!.label).toBe("log: exception")
  })

  it("leaves a normal log alone", () => {
    expect(
      detectLogHealth([
        "GET / 307 in 24ms",
        "GET /dashboard 200 in 185ms",
        "compiled in 765ms",
      ]),
    ).toBeNull()
  })

  it("drops the badge once the log shows the build succeeded again", () => {
    const failed = [
      "error CS0246: missing type",
      "dotnet watch ⚠ Fix the error to continue or press Ctrl+C to exit",
    ]
    expect(detectLogHealth(failed)).not.toBeNull()

    const recovered = [
      ...failed,
      "dotnet watch 🔨 Building src/backend/Eling.Backend...",
      "Build succeeded.",
      "dotnet watch 🌐 Application started",
    ]
    expect(detectLogHealth(recovered)).toBeNull()
  })

  it("keeps the newest failure when an older one was fixed", () => {
    const health = detectLogHealth([
      "error CS1002: ; expected",
      "Build succeeded.",
      "Unhandled exception. System.Exception: later boom",
    ])

    expect(health!.kind).toBe("exception")
  })
})
