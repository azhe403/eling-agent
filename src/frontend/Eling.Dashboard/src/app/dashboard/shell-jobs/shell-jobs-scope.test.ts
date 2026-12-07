import { describe, expect, it } from "vitest"

import { selectAll, selectOnly } from "@/components/workspaces/selection"

import {
  applySelection,
  jobInWorkspace,
  selectionFromParams,
} from "./shell-jobs-scope"

const job = (workingDirectory: string) => ({ workingDirectory })

describe("jobInWorkspace", () => {
  it("shows every job when all workspaces are selected", () => {
    expect(jobInWorkspace(job("C:\\work\\bbone\\svc"), selectAll())).toBe(true)
    expect(jobInWorkspace(job(""), selectAll())).toBe(true)
  })

  it("matches the workspace root itself and anything under it", () => {
    const only = selectOnly("C:\\work\\eling-agent")

    expect(jobInWorkspace(job("C:\\work\\eling-agent"), only)).toBe(true)
    expect(jobInWorkspace(job("C:\\work\\eling-agent\\src\\backend"), only)).toBe(true)
  })

  it("is path bounded: a sibling that shares a prefix is not inside", () => {
    expect(jobInWorkspace(job("C:\\work\\eling-agent-old"), selectOnly("C:\\work\\eling-agent"))).toBe(false)
    expect(jobInWorkspace(job("/srv/ab"), selectOnly("/srv/a"))).toBe(false)
  })

  it("does not put another workspace's job under this one", () => {
    const bbone = "C:\\work\\bbone\\bbone-rbac-mgmt\\bbone-rbac-mgmt-go"

    expect(jobInWorkspace(job(bbone), selectOnly("C:\\work\\eling-agent"))).toBe(false)
    expect(jobInWorkspace(job(bbone), selectOnly(bbone))).toBe(true)
  })

  it("ignores case, trailing separators and the slash style", () => {
    expect(jobInWorkspace(job("c:/work/ELING-agent/"), selectOnly("C:\\work\\eling-agent"))).toBe(true)
    expect(jobInWorkspace(job("C:\\work\\eling-agent\\src"), selectOnly("c:/work/eling-agent/"))).toBe(true)
  })

  it("matches when any one of several selected roots contains the job", () => {
    const selection = { kind: "workspaces", roots: ["/srv/a", "/srv/b"] } as const

    expect(jobInWorkspace(job("/srv/b/app"), selection)).toBe(true)
    expect(jobInWorkspace(job("/srv/c"), selection)).toBe(false)
  })

  it("never matches a relative or blank directory against a selected workspace", () => {
    const only = selectOnly("C:\\work\\eling-agent")

    expect(jobInWorkspace(job("."), only)).toBe(false)
    expect(jobInWorkspace(job(".."), only)).toBe(false)
    expect(jobInWorkspace(job(""), only)).toBe(false)
  })
})

describe("workspace selection in the address", () => {
  it("reads repeated workspace params as an explicit root list and none as all", () => {
    expect(selectionFromParams(new URLSearchParams("workspace=%2Fa&workspace=%2Fb"))).toEqual({
      kind: "workspaces",
      roots: ["/a", "/b"],
    })
    expect(selectionFromParams(new URLSearchParams("sort=status"))).toEqual({ kind: "all" })
  })

  it("writes the selection back without touching the sort or order params", () => {
    const params = applySelection(new URLSearchParams("sort=status&order=desc&workspace=%2Fold"), selectOnly("/new"))

    expect(params.get("sort")).toBe("status")
    expect(params.get("order")).toBe("desc")
    expect(params.getAll("workspace")).toEqual(["/new"])
    expect(applySelection(params, selectAll()).has("workspace")).toBe(false)
  })
})
