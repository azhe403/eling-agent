import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { ApikerEnvironment, ApikerStep } from "./apiker-client"
import { RequestPanel } from "./RequestPanel"
import { emptyInputs } from "./request-inputs"

// The body wrap preference is persisted through the page URL; a router stub
// is enough for it.
vi.mock("next/navigation", () => ({
  useRouter: () => ({ replace: vi.fn(), push: vi.fn() }),
  usePathname: () => "/dashboard/apiker",
  useSearchParams: () => new URLSearchParams(),
}))

// Monaco cannot run in jsdom; the body wiring is what this test pins.
vi.mock("./CodeEditor", () => ({
  CodeEditor: ({ value, label, wrap }: { value: string; label: string; wrap?: boolean }) =>
    <pre aria-label={label} data-wrap={String(wrap)}>{value}</pre>,
}))

function renderPanel(step: ApikerStep) {
  render(
    <RequestPanel
      caption="x"
      step={step}
      environment={undefined}
      inputs={emptyInputs(step.body, step)}
      sending={false}
      onChange={() => {}}
      onSend={() => {}}
    />,
  )
}

const environment: ApikerEnvironment = {
  id: "e1",
  moduleId: "m1",
  name: "dev",
  baseUrl: "https://dev-bbauth.bluebird.id",
  headers: [],
  isDefault: true,
  createdAt: "2026-12-01T00:00:00Z",
  updatedAt: "2026-12-01T00:00:00Z",
}

const pingStep: ApikerStep = { method: "GET", pathOrUrl: "/v1/ping", body: null, bodyType: null, formFields: null }

function renderEditable(env: ApikerEnvironment | undefined, onPathSave = vi.fn()) {
  render(
    <RequestPanel
      caption="x"
      step={pingStep}
      environment={env}
      inputs={emptyInputs(pingStep.body, pingStep)}
      sending={false}
      onChange={() => {}}
      onSend={() => {}}
      onPathSave={onPathSave}
    />,
  )
  return onPathSave
}

describe("RequestPanel", () => {
  it("shows an imported multipart body as field rows", () => {
    renderPanel({
      method: "POST",
      pathOrUrl: "https://x/api",
      body: null,
      bodyType: "multipart",
      formFields: [
        { name: "name", value: "value" },
        { name: "file", value: "a.txt", isFile: true },
      ],
    })

    expect((screen.getByLabelText("Field 1 name") as HTMLInputElement).value).toBe("name")
    expect((screen.getByLabelText("Field 1 value") as HTMLInputElement).value).toBe("value")
    expect(screen.getByLabelText("Field 2 is a file").getAttribute("aria-checked")).toBe("true")
  })

  it("keeps a raw urlencoded body visible while the form has no rows", () => {
    renderPanel({
      method: "POST",
      pathOrUrl: "https://x/api",
      body: "a=1&b=2",
      bodyType: "urlencoded",
      formFields: null,
    })

    expect(screen.getByLabelText("Request body").textContent).toBe("a=1&b=2")
  })

  it("hides the raw editor once the form has rows", () => {
    renderPanel({
      method: "POST",
      pathOrUrl: "https://x/api",
      body: "a=1&b=2",
      bodyType: "urlencoded",
      formFields: [{ name: "a", value: "1" }],
    })

    expect(screen.queryByLabelText("Request body")).toBeNull()
    expect((screen.getByLabelText("Field 1 name") as HTMLInputElement).value).toBe("a")
  })

  it("shows the active base URL beside the editable path, read-only", () => {
    renderEditable(environment)

    expect(screen.getByText("Base: https://dev-bbauth.bluebird.id")).toBeTruthy()
    // It is information, not an input: the URL is not editable in place.
    expect(screen.queryByDisplayValue("https://dev-bbauth.bluebird.id")).toBeNull()
  })

  it("says (no base URL) when the active environment has none", () => {
    renderEditable(undefined)

    expect(screen.getByText("Base: (no base URL)")).toBeTruthy()
  })

  it("shows Save and Cancel only while the draft differs", () => {
    renderEditable(environment)
    const input = screen.getByLabelText("Stored path")
    expect(screen.queryByRole("button", { name: "Save" })).toBeNull()
    expect(screen.queryByRole("button", { name: "Cancel" })).toBeNull()

    fireEvent.change(input, { target: { value: "/v2/ping" } })

    expect(screen.getByRole("button", { name: "Save" })).toBeTruthy()
    expect(screen.getByRole("button", { name: "Cancel" })).toBeTruthy()
  })

  it("Cancel restores the stored path and leaves edit mode", () => {
    renderEditable(environment)
    const input = screen.getByLabelText("Stored path") as HTMLInputElement
    fireEvent.change(input, { target: { value: "/v2/ping" } })

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    expect(input.value).toBe("/v1/ping")
    expect(screen.queryByRole("button", { name: "Save" })).toBeNull()
  })

  it("Escape cancels the edit and Enter saves it", () => {
    const onPathSave = renderEditable(environment)
    const input = screen.getByLabelText("Stored path")

    fireEvent.change(input, { target: { value: " /v2/ping " } })
    fireEvent.keyDown(input, { key: "Escape" })
    expect((input as HTMLInputElement).value).toBe("/v1/ping")

    fireEvent.change(input, { target: { value: " /v2/ping " } })
    fireEvent.keyDown(input, { key: "Enter" })
    expect(onPathSave).toHaveBeenCalledWith("/v2/ping", "GET")
  })

  it("offers every method in the dropdown", async () => {
    renderEditable(environment)

    fireEvent.click(screen.getByLabelText("Method"))

    for (const method of ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"]) {
      expect(await screen.findByRole("option", { name: method })).toBeTruthy()
    }
  })

  it("keeps the method label static when the path is not editable", () => {
    renderPanel(pingStep)

    expect(screen.queryByLabelText("Method")).toBeNull()
    expect(screen.getByText("GET")).toBeTruthy()
  })

  it("toggles body word wrap and remembers it", () => {
    window.localStorage.clear()
    renderPanel({ method: "POST", pathOrUrl: "https://x/api", body: "AAAA", bodyType: null, formFields: null })

    expect(screen.getByLabelText("Request body").getAttribute("data-wrap")).toBe("true")

    fireEvent.click(screen.getByRole("checkbox", { name: "Word wrap" }))

    expect(screen.getByLabelText("Request body").getAttribute("data-wrap")).toBe("false")
    expect(window.localStorage.getItem("eling:apiker:wrap")).toBe("off")
  })
})
