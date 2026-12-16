import { act, renderHook } from "@testing-library/react"
import { describe, expect, it } from "vitest"

import { useInlineDraft } from "./source-inline-edit"

describe("useInlineDraft", () => {
  it("opens on a record, edits its value and closes", () => {
    const { result } = renderHook(() => useInlineDraft())
    expect(result.current.draft).toBeNull()

    act(() => result.current.open("s1", "https://a.example.com"))
    expect(result.current.draft).toEqual({ id: "s1", value: "https://a.example.com" })

    act(() => result.current.change("https://b.example.com"))
    expect(result.current.draft).toEqual({ id: "s1", value: "https://b.example.com" })

    act(() => result.current.close())
    expect(result.current.draft).toBeNull()
  })

  it("change does nothing while no draft is open", () => {
    const { result } = renderHook(() => useInlineDraft())

    act(() => result.current.change("x"))

    expect(result.current.draft).toBeNull()
  })
})
