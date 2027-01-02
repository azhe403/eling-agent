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

  it("clears the file and SQL permissions when switching to MongoDb, and keeps host and database", () => {
    const { result } = renderHook(() => useConnectionForm())
    act(() => result.current.setCreate((prev) => ({
      ...prev,
      provider: "MySql",
      host: "db.internal",
      database: "orders",
      filePath: "/tmp/x.db",
      allowAgentInsert: true,
      allowAgentUpdate: true,
      allowAgentDelete: true,
      allowAgentDdl: true,
      allowAgentDrop: true,
    })))
    act(() => result.current.changeCreateProvider("MongoDb"))
    expect(result.current.create).toMatchObject({
      provider: "MongoDb",
      host: "db.internal",
      database: "orders",
      filePath: "",
      allowAgentInsert: false,
      allowAgentUpdate: false,
      allowAgentDelete: false,
      allowAgentDdl: false,
      allowAgentDrop: false,
    })
  })
})
