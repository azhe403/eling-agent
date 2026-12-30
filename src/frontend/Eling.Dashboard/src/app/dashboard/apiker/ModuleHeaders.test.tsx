import { fireEvent, render, screen, within } from "@testing-library/react"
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

  const renderHeaders = (headers: ApikerModule["headers"]) => {
    mocks.headerResolution.mockResolvedValue({ environment: null, applied: [], skipped: [] })
    render(
      <ModuleHeaders
        module={{ ...apikerModule, headers }}
        inherited={[]}
        environmentName={null}
        environmentNames={["internal", "external"]}
        onChanged={async () => {}}
        onDirtyChange={() => {}}
      />,
    )
  }

  it("lists conditions vertically and edits one inline", () => {
    renderHeaders([{ name: "X-Test", value: "one", onlyInEnvironments: [{ name: "internal", mode: "contains" }] }])

    fireEvent.click(screen.getByLabelText(/Condition for header X-Test/))

    expect(screen.getByRole("list", { name: "Send only when environment is conditions" }).className).toContain("flex-col")

    fireEvent.click(screen.getByRole("button", { name: "Edit condition internal" }))
    const name = screen.getByLabelText("Condition name") as HTMLInputElement
    expect(name.value).toBe("internal")
    fireEvent.change(name, { target: { value: "outernal" } })
    fireEvent.keyDown(name, { key: "Enter" })

    expect(screen.queryByLabelText("Condition name")).toBeNull()
    expect(screen.getByRole("button", { name: "Edit condition outernal" })).toBeTruthy()
  })

  it("suggests the known environments while editing a condition inline", () => {
    renderHeaders([{ name: "X-Test", value: "one", onlyInEnvironments: [{ name: "internal", mode: "exact" }] }])

    fireEvent.click(screen.getByLabelText(/Condition for header X-Test/))
    fireEvent.click(screen.getByRole("button", { name: "Edit condition internal" }))
    fireEvent.change(screen.getByLabelText("Condition name"), { target: { value: "ext" } })
    const field = screen.getByLabelText("Condition name").parentElement as HTMLElement
    fireEvent.click(within(field).getByLabelText("Environment suggestions"))

    const names = screen.getByRole("listbox", { name: "Environment names" })
    expect(within(names).getByRole("option", { name: "external" })).toBeTruthy()
  })

  it("cancels an inline condition edit on Escape", () => {
    renderHeaders([{ name: "X-Test", value: "one", onlyInEnvironments: [{ name: "internal", mode: "exact" }] }])

    fireEvent.click(screen.getByLabelText(/Condition for header X-Test/))
    fireEvent.click(screen.getByRole("button", { name: "Edit condition internal" }))
    fireEvent.change(screen.getByLabelText("Condition name"), { target: { value: "changed" } })
    fireEvent.keyDown(screen.getByLabelText("Condition name"), { key: "Escape" })

    expect(screen.queryByLabelText("Condition name")).toBeNull()
    expect(screen.getByRole("button", { name: "Edit condition internal" })).toBeTruthy()
  })

  it("removes a condition chip", () => {
    renderHeaders([{ name: "X-Test", value: "one", onlyInEnvironments: [{ name: "internal", mode: "contains" }] }])

    fireEvent.click(screen.getByLabelText(/Condition for header X-Test/))
    fireEvent.click(screen.getByLabelText("Remove internal"))

    expect(screen.queryByRole("button", { name: "Edit condition internal" })).toBeNull()
  })

  it("shows always when a header has no condition", () => {
    renderHeaders([{ name: "X-Test", value: "one" }])

    const button = screen.getByRole("button", { name: "Condition for header X-Test: always" })
    expect(button.textContent).toContain("always")
    expect(button.getAttribute("title")).toBe("Environment condition: always")
  })

  it("shows a funnel count with the full summary in the tooltip", () => {
    renderHeaders([{
      name: "X-Test",
      value: "one",
      onlyInEnvironments: [{ name: "internal", mode: "contains" }, { name: "dev" }],
      exceptInEnvironments: [{ name: "production" }],
    }])

    const button = screen.getByRole("button", { name: /Condition for header X-Test: only: internal/ })
    expect(button.textContent).toContain("3")
    expect(button.getAttribute("title"))
      .toBe("Environment condition: only: internal (contains), dev · except: production")
  })
})
