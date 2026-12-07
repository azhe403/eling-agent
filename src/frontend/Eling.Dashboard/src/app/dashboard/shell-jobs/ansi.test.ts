import { describe, expect, it } from "vitest"

import { stripAnsi } from "./ansi"

const ESC = String.fromCharCode(27)

describe("stripAnsi", () => {
  it("removes the colour codes a CLI wraps around its output", () => {
    const line = `${ESC}[0;92mWails CLI${ESC}[0m ${ESC}[0;31mv2.17.0${ESC}[0m`

    expect(stripAnsi(line)).toBe("Wails CLI v2.17.0")
  })

  it("removes the stacked codes the Wails progress lines carry", () => {
    const line = `  ${ESC}[90m${ESC}[90m${ESC}[0m${ESC}[0m ${ESC}[39m${ESC}[39mGenerating bindings: ${ESC}[0m${ESC}[0mDone.`

    expect(stripAnsi(line)).toBe("   Generating bindings: Done.")
  })

  it("removes cursor and erase sequences, not only colours", () => {
    expect(stripAnsi(`${ESC}[2K${ESC}[1Gbuilding${ESC}[?25l`)).toBe("building")
  })

  it("removes an operating system command such as a window title", () => {
    expect(stripAnsi(`${ESC}]0;wails dev\u0007ready`)).toBe("ready")
  })

  it("leaves plain text, brackets and an unrelated escape-free line alone", () => {
    expect(stripAnsi("[INFO] 5 > 3 && done [0m")).toBe("[INFO] 5 > 3 && done [0m")
    expect(stripAnsi("")).toBe("")
  })
})
