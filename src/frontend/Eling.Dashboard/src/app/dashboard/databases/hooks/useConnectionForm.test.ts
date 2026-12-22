import { act, renderHook } from "@testing-library/react"
import { describe, expect, it } from "vitest"

import type { DbConn } from "../types"
import { useConnectionForm } from "./useConnectionForm"

const connection = {
  id: "c1",
  name: "pg@local",
  provider: "PostgreSql",
  environment: "Development",
  allowAgentMutations: false,
  requireApprovalForMutations: true,
  allowAgentDdl: true,
} as DbConn

describe("useConnectionForm", () => {
  it("sends create/alter and drop as separate permissions when editing", () => {
    const { result } = renderHook(() => useConnectionForm())
    act(() => result.current.openEdit(connection))
    expect(result.current.editPayload()).toMatchObject({ allowAgentDdl: true, allowAgentDrop: false })

    act(() => result.current.setEdit((prev) => (prev ? { ...prev, allowAgentDdl: false, allowAgentDrop: true } : prev)))
    expect(result.current.editPayload()).toMatchObject({ allowAgentDdl: false, allowAgentDrop: true })
  })
})
