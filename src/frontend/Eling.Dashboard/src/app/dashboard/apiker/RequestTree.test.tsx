import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { ApikerRequest } from "./apiker-client"
import { RequestTree } from "./RequestTree"

const request: ApikerRequest = {
  id: "req-1",
  moduleId: "m1",
  name: "username=tester",
  source: "manual",
  steps: [{ method: "GET", pathOrUrl: "https://x/api", body: null }],
  folder: null,
}

function renderTree({
  requests = [request],
  hasSpecSource = true,
  urlSourceActive = false,
  openFolders = new Set<string>(),
}: {
  requests?: ApikerRequest[]
  hasSpecSource?: boolean
  urlSourceActive?: boolean
  openFolders?: ReadonlySet<string>
} = {}) {
  const onRenameRequest = vi.fn()
  const onCreateEndpoint = vi.fn()
  render(
    <RequestTree
      moduleId="m1"
      requests={requests}
      indent={0}
      openFolders={openFolders}
      onToggle={() => {}}
      onOpen={() => {}}
      onDeleteRequest={() => {}}
      onRenameRequest={onRenameRequest}
      presetsByRequest={{}}
      runningIds={new Set()}
      onSavePreset={() => {}}
      onOpenPreset={() => {}}
      onDeletePreset={() => {}}
      onRenamePreset={() => {}}
      onDuplicatePreset={() => {}}
      onCreateEndpoint={onCreateEndpoint}
      hasSpecSource={hasSpecSource}
      urlSourceActive={urlSourceActive}
    />,
  )
  return { onRenameRequest, onCreateEndpoint }
}

describe("RequestTree rename", () => {
  it("renames a request inline from its actions menu", () => {
    const { onRenameRequest } = renderTree()

    fireEvent.click(screen.getByRole("button", { name: "Request actions" }))
    fireEvent.click(screen.getByText("Rename"))
    fireEvent.change(screen.getByLabelText("New name for username=tester"), {
      target: { value: "  custom name  " },
    })
    fireEvent.click(screen.getByRole("button", { name: "Save" }))

    expect(onRenameRequest).toHaveBeenCalledWith(request, "custom name")
  })

  it("cancels the rename without calling it", () => {
    const { onRenameRequest } = renderTree()

    fireEvent.click(screen.getByRole("button", { name: "Request actions" }))
    fireEvent.click(screen.getByText("Rename"))
    fireEvent.change(screen.getByLabelText("New name for username=tester"), {
      target: { value: "changed" },
    })
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    expect(onRenameRequest).not.toHaveBeenCalled()
    expect(screen.getByText("username=tester")).toBeTruthy()
  })
})

describe("RequestTree method badge", () => {
  it("shows the method as its own badge beside the name", () => {
    renderTree({
      requests: [{ ...request, name: "/api/memories", steps: [{ method: "POST", pathOrUrl: "https://x/api", body: null }] }],
    })

    expect(screen.getByText("POST")).toBeTruthy()
    expect(screen.getByText("/api/memories")).toBeTruthy()
  })
})

describe("RequestTree manual endpoints", () => {
  it("marks a manual request as detached only with a URL source", () => {
    renderTree({ hasSpecSource: true, urlSourceActive: true })
    expect(screen.getByText("detached")).toBeTruthy()

    renderTree({ hasSpecSource: true, urlSourceActive: false })
    expect(screen.getAllByText("manual")).toHaveLength(1)
  })

  it("hides the badge when the module has no spec source", () => {
    renderTree({ hasSpecSource: false, urlSourceActive: false })

    expect(screen.queryByText("manual")).toBeNull()
    expect(screen.queryByText("detached")).toBeNull()
  })

  it("adds an endpoint from a folder row", () => {
    const { onCreateEndpoint } = renderTree({
      requests: [{ ...request, folder: "a/b" }],
      openFolders: new Set(["m1:a"]),
    })

    fireEvent.click(screen.getByRole("button", { name: "New endpoint in b" }))

    expect(onCreateEndpoint).toHaveBeenCalledWith("a/b")
  })
})
