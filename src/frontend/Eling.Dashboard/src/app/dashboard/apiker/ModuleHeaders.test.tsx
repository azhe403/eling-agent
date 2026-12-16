import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { ApikerModule } from "./apiker-client"
import { ModuleHeaders } from "./ModuleHeaders"

const mocks = vi.hoisted(() => ({ updateModule: vi.fn(), headerResolution: vi.fn() }))

vi.mock("./apiker-client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("./apiker-client")>()
  return { ...actual, apikerApi: { ...actual.apikerApi, ...mocks } }
})

const apikerModule: ApikerModule = {
  id: "m1",
  name: "Orders",
  parentId: null,
  description: null,
  updatedAt: "2026-12-01T00:00:00Z",
  headers: [{ name: "X-Test", value: "one" }],
}

describe("ModuleHeaders", () => {
  it("cancels edits back to the stored headers without calling the API", () => {
    mocks.headerResolution.mockResolvedValue({ environment: null, applied: [], skipped: [] })
    render(
      <ModuleHeaders
        module={apikerModule}
        inherited={[]}
        environmentName={null}
        environmentNames={[]}
        onChanged={async () => {}}
        onDirtyChange={() => {}}
      />,
    )

    fireEvent.change(screen.getByLabelText("Header value"), { target: { value: "two" } })
    expect((screen.getByLabelText("Header value") as HTMLInputElement).value).toBe("two")

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    expect((screen.getByLabelText("Header value") as HTMLInputElement).value).toBe("one")
    expect(mocks.updateModule).not.toHaveBeenCalled()
  })
})
