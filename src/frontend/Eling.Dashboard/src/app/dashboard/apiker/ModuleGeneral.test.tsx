import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { ApikerModule } from "./apiker-client"
import { ModuleGeneral } from "./ModuleGeneral"

const mocks = vi.hoisted(() => ({ updateModule: vi.fn() }))

vi.mock("./apiker-client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("./apiker-client")>()
  return { ...actual, apikerApi: { ...actual.apikerApi, ...mocks } }
})

const apikerModule: ApikerModule = {
  id: "m1",
  name: "Orders",
  parentId: null,
  description: "Order APIs",
  updatedAt: "2026-12-01T00:00:00Z",
  headers: [],
}

describe("ModuleGeneral", () => {
  it("cancels edits back to the stored module without calling the API", () => {
    render(
      <ModuleGeneral
        module={apikerModule}
        tree={[{ id: "m1", name: "Orders", parentId: null, children: [] }]}
        childCount={0}
        endpointCount={0}
        onChanged={async () => {}}
        onDelete={async () => {}}
        onDirtyChange={() => {}}
      />,
    )

    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Changed" } })
    fireEvent.change(screen.getByLabelText("Description (optional)"), { target: { value: "Changed too" } })
    expect((screen.getByLabelText("Name") as HTMLInputElement).value).toBe("Changed")

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    expect((screen.getByLabelText("Name") as HTMLInputElement).value).toBe("Orders")
    expect((screen.getByLabelText("Description (optional)") as HTMLInputElement).value).toBe("Order APIs")
    expect(mocks.updateModule).not.toHaveBeenCalled()
  })
})
