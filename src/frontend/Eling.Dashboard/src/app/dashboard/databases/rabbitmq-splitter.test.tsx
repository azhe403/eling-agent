import { describe, it, expect, vi, afterEach } from "vitest"
import { cleanup, fireEvent, render, screen } from "@testing-library/react"

import {
  RMQ_TREE_WIDTH,
  RMQ_TREE_WIDTH_KEY,
  RmqSplitter,
  clampRmqTreeWidth,
  keyboardRmqTreeWidth,
  parseRmqTreeWidth,
  readRmqTreeWidth,
  writeRmqTreeWidth,
} from "./components/rabbitmq/RmqSplitter"

afterEach(() => {
  cleanup()
  localStorage.clear()
})

describe("clampRmqTreeWidth", () => {
  it("keeps the tree between its minimum and maximum, and falls back to the default for a non-number", () => {
    expect(clampRmqTreeWidth(100)).toBe(RMQ_TREE_WIDTH.min)
    expect(clampRmqTreeWidth(900)).toBe(RMQ_TREE_WIDTH.max)
    expect(clampRmqTreeWidth(300.4)).toBe(300)
    expect(clampRmqTreeWidth(Number.NaN)).toBe(RMQ_TREE_WIDTH.initial)
  })
})

describe("parseRmqTreeWidth", () => {
  it("accepts a stored number, clamped, and nothing else", () => {
    expect(parseRmqTreeWidth(900)).toBe(RMQ_TREE_WIDTH.max)
    expect(parseRmqTreeWidth("300")).toBeNull()
    expect(parseRmqTreeWidth(Number.NaN)).toBeNull()
  })
})

describe("keyboardRmqTreeWidth", () => {
  it("steps with the arrows, jumps with Home and End, and ignores other keys", () => {
    expect(keyboardRmqTreeWidth("ArrowLeft", 360)).toBe(344)
    expect(keyboardRmqTreeWidth("ArrowRight", 360)).toBe(376)
    expect(keyboardRmqTreeWidth("Home", 360)).toBe(RMQ_TREE_WIDTH.min)
    expect(keyboardRmqTreeWidth("End", 360)).toBe(RMQ_TREE_WIDTH.max)
    expect(keyboardRmqTreeWidth("ArrowRight", RMQ_TREE_WIDTH.max)).toBe(RMQ_TREE_WIDTH.max)
    expect(keyboardRmqTreeWidth("a", 360)).toBeNull()
  })
})

describe("remembered width", () => {
  it("stores a width, reads it back, and forgets it with null", () => {
    writeRmqTreeWidth(300)
    expect(localStorage.getItem(RMQ_TREE_WIDTH_KEY)).toBe("300")
    expect(readRmqTreeWidth()).toBe(300)

    writeRmqTreeWidth(null)
    expect(localStorage.getItem(RMQ_TREE_WIDTH_KEY)).toBeNull()
    expect(readRmqTreeWidth()).toBeNull()
  })

  it("reads nothing from a stored value that is not JSON", () => {
    localStorage.setItem(RMQ_TREE_WIDTH_KEY, "not json")
    expect(readRmqTreeWidth()).toBeNull()
  })
})

describe("RmqSplitter", () => {
  it("is a keyboard-focusable vertical separator that reports its width", () => {
    render(<RmqSplitter width={360} onResize={vi.fn()} onCommit={vi.fn()} onReset={vi.fn()} />)

    const separator = screen.getByRole("separator", { name: "Resize the name tree and detail" })
    expect(separator.getAttribute("aria-orientation")).toBe("vertical")
    expect(separator.getAttribute("aria-valuenow")).toBe("360")
    expect(separator.getAttribute("tabindex")).toBe("0")
  })

  it("resizes and commits on an arrow key", () => {
    const onResize = vi.fn()
    const onCommit = vi.fn()
    render(<RmqSplitter width={360} onResize={onResize} onCommit={onCommit} onReset={vi.fn()} />)

    fireEvent.keyDown(screen.getByRole("separator"), { key: "ArrowRight" })
    expect(onResize).toHaveBeenLastCalledWith(376)
    expect(onCommit).toHaveBeenLastCalledWith(376)
  })

  it("resets on double-click", () => {
    const onReset = vi.fn()
    render(<RmqSplitter width={400} onResize={vi.fn()} onCommit={vi.fn()} onReset={onReset} />)

    fireEvent.doubleClick(screen.getByRole("separator"))
    expect(onReset).toHaveBeenCalledTimes(1)
  })
})
