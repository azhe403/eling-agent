import { describe, expect, it, vi } from "vitest"
import { isValidElement, type ReactNode } from "react"

vi.mock("next/font/google", () => ({
  Geist: () => ({ variable: "" }),
  Geist_Mono: () => ({ variable: "" }),
}))

import RootLayout from "@/app/layout"

/** True when the element tree under `node` contains an element with this test id. */
function containsTestId(node: ReactNode, testId: string): boolean {
  if (Array.isArray(node)) return node.some((child) => containsTestId(child, testId))
  if (!isValidElement(node)) return false
  const props = node.props as { "data-testid"?: string; children?: ReactNode }
  if (props["data-testid"] === testId) return true
  return containsTestId(props.children, testId)
}

describe("RootLayout", () => {
  it("renders its children, so every page below it shows", () => {
    const tree = RootLayout({ children: <main data-testid="page-marker" /> })

    expect(containsTestId(tree, "page-marker")).toBe(true)
  })
})
