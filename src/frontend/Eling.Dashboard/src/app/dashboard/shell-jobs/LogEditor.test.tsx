import { render, screen, waitFor } from "@testing-library/react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { LogEditor } from "./LogEditor"

const ESC = String.fromCharCode(27)

const fake = vi.hoisted(() => ({
  decorations: [] as unknown[],
  setValue: vi.fn(),
  executeEdits: vi.fn(),
  setScrollTop: vi.fn(),
  updateOptions: vi.fn(),
  revealLine: vi.fn(),
  scrollTop: 0,
  scrollHeight: 100,
  scrollHandler: null as (() => void) | null,
}))

vi.mock("monaco-editor", () => ({
  Range: class {
    constructor(
      readonly startLineNumber: number,
      readonly startColumn: number,
      readonly endLineNumber: number,
      readonly endColumn: number,
    ) {}
  },
  editor: {
    defineTheme: vi.fn(),
    create: (host: HTMLElement, options: { ariaLabel?: string }) => {
      const input = document.createElement("textarea")
      input.setAttribute("aria-label", options.ariaLabel ?? "")
      host.appendChild(input)
      return {
        createDecorationsCollection: () => ({ set: (next: unknown[]) => { fake.decorations = next } }),
        executeEdits: fake.executeEdits,
        setScrollTop: fake.setScrollTop,
        updateOptions: fake.updateOptions,
        setValue: fake.setValue,
        revealLine: fake.revealLine,
        getModel: () => ({ getLineCount: () => 1, getLineMaxColumn: () => 1 }),
        onDidScrollChange: (handler: () => void) => { fake.scrollHandler = handler },
        getLayoutInfo: () => ({ height: 100 }),
        getScrollHeight: () => fake.scrollHeight,
        getScrollTop: () => fake.scrollTop,
        dispose: vi.fn(),
      }
    },
  },
}))

describe("LogEditor", () => {
  beforeEach(() => {
    fake.scrollTop = 0
    fake.scrollHeight = 100
  })

  it("declares a read-only log editor with a name for assistive technology", async () => {
    render(<LogEditor lines={[]} onScroll={() => {}} />)

    expect(await screen.findByRole("textbox", { name: "Shell job log" })).toBeDefined()
  })

  it("keeps the raw lines and turns their ANSI colours into decorations", async () => {
    render(<LogEditor lines={[`${ESC}[0;92mWails CLI${ESC}[0m`, "second"]} onScroll={() => {}} />)
    await screen.findByRole("textbox", { name: "Shell job log" })

    expect(screen.getByTestId("log-editor").getAttribute("data-lines")).toBe("2")
    await waitFor(() => expect(fake.decorations).toHaveLength(1))
    expect((fake.decorations[0] as { options: { inlineClassName: string } }).options.inlineClassName).toBe("ansi-fg-92")
  })

  it("uses Monaco's word wrap option when the reader changes it", async () => {
    fake.updateOptions.mockClear()
    const { rerender } = render(<LogEditor lines={["one"]} onScroll={() => {}} />)
    await screen.findByRole("textbox", { name: "Shell job log" })
    fake.updateOptions.mockClear()

    rerender(<LogEditor lines={["one"]} wordWrap="off" onScroll={() => {}} />)

    await waitFor(() => expect(fake.updateOptions).toHaveBeenCalledWith({ wordWrap: "off" }))
  })

  it("reveals the newest line when auto scroll is on", async () => {
    fake.revealLine.mockClear()
    const { rerender } = render(<LogEditor lines={["one"]} onScroll={() => {}} />)
    await screen.findByRole("textbox", { name: "Shell job log" })
    fake.revealLine.mockClear()

    rerender(<LogEditor lines={["one", "two"]} onScroll={() => {}} autoScroll />)

    await waitFor(() => expect(fake.revealLine).toHaveBeenCalledWith(1))
  })

  it("a wrap change neither turns auto scroll off nor leaves the newest line", async () => {
    const onScroll = vi.fn()
    const { rerender } = render(<LogEditor lines={["one"]} onScroll={onScroll} autoScroll />)
    await screen.findByRole("textbox", { name: "Shell job log" })

    // Seed the last scroll sample, then reflow: taller content, same top.
    fake.scrollTop = 0
    fake.scrollHeight = 100
    fake.scrollHandler?.()
    onScroll.mockClear()
    fake.revealLine.mockClear()

    fake.scrollHeight = 400
    rerender(<LogEditor lines={["one"]} wordWrap="off" onScroll={onScroll} autoScroll />)
    await waitFor(() => expect(fake.updateOptions).toHaveBeenCalledWith({ wordWrap: "off" }))

    // The event the reflow fired is ignored...
    fake.scrollHandler?.()
    expect(onScroll).not.toHaveBeenCalled()
    // ...and following stayed on, so the view goes back to the newest line.
    expect(fake.revealLine).toHaveBeenCalledWith(1)

    // A real reader scroll still decides.
    fake.scrollTop = 250
    fake.scrollHandler?.()
    expect(onScroll).toHaveBeenCalledWith(false)
  })

  it("replaces the model on a new tail and restores the previous viewport", async () => {
    const { rerender } = render(<LogEditor lines={["one"]} onScroll={() => {}} />)
    await screen.findByRole("textbox", { name: "Shell job log" })
    fake.setValue.mockClear()
    fake.setScrollTop.mockClear()

    rerender(<LogEditor lines={["one", "two"]} onScroll={() => {}} />)

    expect(fake.setValue).toHaveBeenCalledWith("one\ntwo")
    expect(fake.setScrollTop).toHaveBeenCalledWith(0)
  })
})
