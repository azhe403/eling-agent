import { render, waitFor } from "@testing-library/react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { CodeEditor } from "./CodeEditor"

// Monaco cannot run in jsdom: a fake editor records the options it is created
// with and every later updateOptions call.
const monaco = vi.hoisted(() => ({
  options: null as Record<string, unknown> | null,
  updates: [] as Array<Record<string, unknown>>,
}))

vi.mock("monaco-editor", () => {
  const editor = {
    updateOptions: (next: Record<string, unknown>) => { monaco.updates.push(next) },
    onDidChangeModelContent: () => {},
    addCommand: () => {},
    getValue: () => "",
    setValue: () => {},
    dispose: () => {},
  }
  return {
    editor: {
      create: (_host: unknown, options: Record<string, unknown>) => {
        monaco.options = options
        return editor
      },
    },
    KeyMod: { CtrlCmd: 0 },
    KeyCode: { Enter: 0 },
  }
})

describe("CodeEditor", () => {
  beforeEach(() => {
    monaco.options = null
    monaco.updates.length = 0
  })

  it("wraps long lines by default and hides the sideways scrollbar", async () => {
    render(<CodeEditor value="" label="Body" height={100} />)

    await waitFor(() => expect(monaco.options).not.toBeNull())
    expect(monaco.options!.wordWrap).toBe("on")
    expect(monaco.options!.scrollbar).toEqual({ horizontal: "hidden" })
  })

  it("turns wrapping off and on again from the prop", async () => {
    const { rerender } = render(<CodeEditor value="" label="Body" height={100} wrap={false} />)
    await waitFor(() => expect(monaco.options).not.toBeNull())
    expect(monaco.options!.wordWrap).toBe("off")

    rerender(<CodeEditor value="" label="Body" height={100} wrap />)

    await waitFor(() =>
      expect(monaco.updates.at(-1)).toEqual({ wordWrap: "on", scrollbar: { horizontal: "hidden" } }))
  })
})
