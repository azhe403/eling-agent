import { render, screen, waitFor } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { LogsViewer } from "./LogsViewer"

const fake = vi.hoisted(() => ({
  decorations: [] as unknown[],
  setValue: vi.fn(),
  setScrollTop: vi.fn(),
  updateOptions: vi.fn(),
  revealLine: vi.fn(),
  setTheme: vi.fn(),
}))

const themeState = vi.hoisted(() => ({ resolvedTheme: "dark" as string | undefined }))

vi.mock("next-themes", () => ({ useTheme: () => ({ resolvedTheme: themeState.resolvedTheme }) }))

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
    setTheme: fake.setTheme,
    create: (host: HTMLElement, options: { ariaLabel?: string }) => {
      const input = document.createElement("textarea")
      input.setAttribute("aria-label", options.ariaLabel ?? "")
      host.appendChild(input)
      return {
        createDecorationsCollection: () => ({ set: (next: unknown[]) => { fake.decorations = next } }),
        setScrollTop: fake.setScrollTop,
        updateOptions: fake.updateOptions,
        setValue: fake.setValue,
        revealLine: fake.revealLine,
        getModel: () => ({ getLineCount: () => 1 }),
        onDidScrollChange: vi.fn(),
        getLayoutInfo: () => ({ height: 100 }),
        getScrollHeight: () => 100,
        getScrollTop: () => 0,
        dispose: vi.fn(),
      }
    },
  },
}))

const classesOf = () =>
  fake.decorations.map((d) => (d as { options: { inlineClassName: string } }).options.inlineClassName)

describe("LogsViewer", () => {
  it("declares a read-only log editor with a name for assistive technology", async () => {
    render(<LogsViewer lines={[]} onScroll={() => {}} />)

    expect(await screen.findByRole("textbox", { name: "Backend log" })).toBeDefined()
  })

  it("paints only the non-info lines with their level class", async () => {
    render(
      <LogsViewer
        lines={[
          "2026-12-09 [INF] fine",
          "2026-12-09 [WRN] careful",
          "2026-12-09 [ERR] boom",
          "2026-12-09 [DBG] detail",
          '{"Level":"Warning","MessageTemplate":"jsonl"}',
        ]}
        onScroll={() => {}}
      />,
    )
    await screen.findByRole("textbox", { name: "Backend log" })

    await waitFor(() => expect(fake.decorations).toHaveLength(4))
    expect(classesOf()).toEqual(["log-line-warn", "log-line-error", "log-line-debug", "log-line-warn"])
  })

  it("uses Monaco's word wrap option when the reader changes it", async () => {
    const { rerender } = render(<LogsViewer lines={["one"]} onScroll={() => {}} />)
    await screen.findByRole("textbox", { name: "Backend log" })
    fake.updateOptions.mockClear()

    rerender(<LogsViewer lines={["one"]} wordWrap="on" onScroll={() => {}} />)

    await waitFor(() => expect(fake.updateOptions).toHaveBeenCalledWith({ wordWrap: "on" }))
  })

  it("reveals the newest line when auto scroll is on", async () => {
    const { rerender } = render(<LogsViewer lines={["one"]} onScroll={() => {}} />)
    await screen.findByRole("textbox", { name: "Backend log" })
    fake.revealLine.mockClear()

    rerender(<LogsViewer lines={["one", "two"]} onScroll={() => {}} autoScroll />)

    await waitFor(() => expect(fake.revealLine).toHaveBeenCalledWith(1))
  })

  it("replaces the model on a new tail and restores the previous viewport", async () => {
    const { rerender } = render(<LogsViewer lines={["one"]} onScroll={() => {}} />)
    await screen.findByRole("textbox", { name: "Backend log" })
    fake.setValue.mockClear()
    fake.setScrollTop.mockClear()

    rerender(<LogsViewer lines={["one", "two"]} onScroll={() => {}} />)

    expect(fake.setValue).toHaveBeenCalledWith("one\ntwo")
    expect(fake.setScrollTop).toHaveBeenCalledWith(0)
  })

  it("follows the dashboard theme instead of a fixed dark editor", async () => {
    themeState.resolvedTheme = "dark"
    const { rerender } = render(<LogsViewer lines={["one"]} onScroll={() => {}} />)
    await screen.findByRole("textbox", { name: "Backend log" })
    await waitFor(() => expect(fake.setTheme).toHaveBeenLastCalledWith("eling-logs-dark"))

    themeState.resolvedTheme = "light"
    rerender(<LogsViewer lines={["one"]} onScroll={() => {}} />)

    await waitFor(() => expect(fake.setTheme).toHaveBeenLastCalledWith("eling-logs-light"))
  })
})
