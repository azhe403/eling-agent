import { act, render, waitFor } from "@testing-library/react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { useMonacoEditor, type MonacoEditorCallbacks, type MonacoEditorOptions } from "./use-monaco-editor"

type FakeEditor = {
  options: Record<string, unknown>
  updates: Array<Record<string, unknown>>
  disposed: boolean
  value: string
  scrollTop: number
  contentListener: (() => void) | null
  scrollListener: ((event: { scrollTop: number; scrollHeight: number }) => void) | null
}

// Monaco cannot run in jsdom: a fake editor records creation, option updates
// and disposal, and exposes the listeners the hook registers.
const mocks = vi.hoisted(() => ({ editors: [] as FakeEditor[] }))

vi.mock("monaco-editor", () => ({
  editor: {
    create: (_host: unknown, options: Record<string, unknown>) => {
      const editor = {
        options,
        updates: [] as Array<Record<string, unknown>>,
        disposed: false,
        value: String(options.value ?? ""),
        scrollTop: 0,
        contentListener: null as (() => void) | null,
        scrollListener: null as ((event: { scrollTop: number; scrollHeight: number }) => void) | null,
        updateOptions(next: Record<string, unknown>) { this.updates.push(next) },
        onDidChangeModelContent(listener: () => void) { this.contentListener = listener },
        onDidScrollChange(listener: (event: { scrollTop: number; scrollHeight: number }) => void) {
          this.scrollListener = listener
        },
        getValue() { return this.value },
        // Like Monaco, replacing the model text drops the viewport to the top.
        setValue(next: string) { this.value = next; this.scrollTop = 0 },
        getScrollTop() { return this.scrollTop },
        setScrollTop(next: number) { this.scrollTop = next },
        getLayoutInfo() { return { height: 300 } },
        dispose() { this.disposed = true },
      }
      mocks.editors.push(editor)
      return editor
    },
  },
  KeyMod: { CtrlCmd: 1 },
  KeyCode: { Enter: 2 },
}))

// The hook needs a real host element, so the harness renders the div the
// returned ref is attached to.
function Harness({ options, callbacks }: { options: MonacoEditorOptions; callbacks?: MonacoEditorCallbacks }) {
  const { hostRef, ready } = useMonacoEditor(options, callbacks)
  return <div ref={hostRef} data-ready={String(ready)} />
}

describe("useMonacoEditor", () => {
  beforeEach(() => {
    mocks.editors.length = 0
  })

  it("creates the editor once and disposes it on unmount", async () => {
    const onMount = vi.fn()
    const { rerender, unmount } = render(<Harness options={{ value: "a" }} callbacks={{ onMount }} />)

    await waitFor(() => expect(mocks.editors).toHaveLength(1))
    rerender(<Harness options={{ value: "a" }} callbacks={{ onMount }} />)
    await waitFor(() => expect(onMount).toHaveBeenCalledTimes(1))
    expect(mocks.editors).toHaveLength(1)
    expect(mocks.editors[0].disposed).toBe(false)

    unmount()

    expect(mocks.editors[0].disposed).toBe(true)
  })

  it("updates only the options that changed", async () => {
    const { rerender } = render(<Harness options={{ value: "a", wordWrap: "on" }} />)

    await waitFor(() => expect(mocks.editors).toHaveLength(1))
    expect(mocks.editors[0].updates).toHaveLength(0)

    rerender(<Harness options={{ value: "a", wordWrap: "off" }} />)

    await waitFor(() => expect(mocks.editors[0].updates.at(-1)).toEqual({ wordWrap: "off" }))
  })

  it("sets a new value but keeps the scroll position", async () => {
    const { rerender } = render(<Harness options={{ value: "old" }} />)
    await waitFor(() => expect(mocks.editors).toHaveLength(1))
    const editor = mocks.editors[0]
    editor.scrollTop = 42

    rerender(<Harness options={{ value: "new" }} />)

    await waitFor(() => expect(editor.value).toBe("new"))
    expect(editor.scrollTop).toBe(42)
  })

  it("forwards value and scroll changes to the callbacks", async () => {
    const onValueChange = vi.fn()
    const onScrollChange = vi.fn()
    render(<Harness options={{ value: "" }} callbacks={{ onValueChange, onScrollChange }} />)
    await waitFor(() => expect(mocks.editors).toHaveLength(1))
    const editor = mocks.editors[0]

    act(() => {
      editor.value = "typed"
      editor.contentListener?.()
    })
    act(() => {
      editor.scrollListener?.({ scrollTop: 10, scrollHeight: 500 })
    })

    expect(onValueChange).toHaveBeenCalledWith("typed")
    expect(onScrollChange).toHaveBeenCalledWith({ scrollTop: 10, scrollHeight: 500, clientHeight: 300 })
  })
})
