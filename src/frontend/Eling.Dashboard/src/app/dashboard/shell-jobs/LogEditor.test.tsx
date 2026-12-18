import { act, render, screen, waitFor } from "@testing-library/react"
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

  it("a wrap change in either direction never touches auto scroll", async () => {
    const onScroll = vi.fn()
    const { rerender } = render(<LogEditor lines={["one"]} onScroll={onScroll} autoScroll wordWrap="on" />)
    await screen.findByRole("textbox", { name: "Shell job log" })
    fake.scrollTop = 0
    fake.scrollHeight = 200
    fake.scrollHandler?.()
    onScroll.mockClear()
    fake.revealLine.mockClear()

    // on -> off: the content shrinks and Monaco clamps the top.
    rerender(<LogEditor lines={["one"]} onScroll={onScroll} autoScroll wordWrap="off" />)
    expect(fake.updateOptions).toHaveBeenCalledWith({ wordWrap: "off" })
    fake.scrollTop = 120
    fake.scrollHeight = 150
    fake.scrollHandler?.()
    expect(onScroll).not.toHaveBeenCalled()
    expect(fake.revealLine).toHaveBeenCalledWith(1)

    // off -> on: the content grows, the top stays.
    fake.revealLine.mockClear()
    rerender(<LogEditor lines={["one"]} onScroll={onScroll} autoScroll wordWrap="on" />)
    expect(fake.updateOptions).toHaveBeenCalledWith({ wordWrap: "on" })
    fake.scrollHeight = 500
    fake.scrollHandler?.()
    expect(onScroll).not.toHaveBeenCalled()
    expect(fake.revealLine).toHaveBeenCalledWith(1)

    // Once the layout settles, a real reader scroll still decides.
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0))
    })
    fake.scrollTop = 300
    fake.scrollHandler?.()
    expect(onScroll).toHaveBeenCalledWith(false)
  })

  it("a wrap change with auto scroll off leaves it off", async () => {
    const onScroll = vi.fn()
    const { rerender } = render(<LogEditor lines={["one"]} onScroll={onScroll} wordWrap="on" />)
    await screen.findByRole("textbox", { name: "Shell job log" })
    fake.revealLine.mockClear()
    onScroll.mockClear()

    rerender(<LogEditor lines={["one"]} onScroll={onScroll} wordWrap="off" />)
    expect(fake.updateOptions).toHaveBeenCalledWith({ wordWrap: "off" })
    fake.scrollTop = 0
    fake.scrollHeight = 400
    fake.scrollHandler?.()

    // No event changes the choice, and nothing jumps to the newest line.
    expect(onScroll).not.toHaveBeenCalled()
    expect(fake.revealLine).not.toHaveBeenCalled()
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
