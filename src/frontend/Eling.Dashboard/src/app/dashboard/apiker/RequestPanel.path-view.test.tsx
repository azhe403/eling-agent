import { act, fireEvent, render, screen, waitFor } from "@testing-library/react"
import { afterEach, describe, expect, it, vi } from "vitest"

import { apikerApi, type ApikerEnvironment, type ApikerPathParam, type ApikerPathView, type ApikerPathViewRequest, type ApikerQueryInPath, type ApikerStep } from "./apiker-client"
import { RequestPanel } from "./RequestPanel"
import { emptyInputs } from "./request-inputs"

vi.mock("next/navigation", () => ({
  useRouter: () => ({ replace: vi.fn(), push: vi.fn() }),
  usePathname: () => "/dashboard/apiker",
  useSearchParams: () => new URLSearchParams(),
}))

vi.mock("./CodeEditor", () => ({
  CodeEditor: ({ value, label }: { value: string; label: string }) => <pre aria-label={label}>{value}</pre>,
}))

// A stand-in for the server's path view, so the panel's dirty and save logic runs as it would live.
function serverView(req: ApikerPathViewRequest, setting: ApikerQueryInPath): ApikerPathView {
  const rows = req.params ?? []
  const text = req.path !== undefined
    ? req.path + (rows.length ? "?" + rows.map((r) => (r.value === null ? r.name : `${r.name}=${r.value}`)).join("&") : "")
    : (req.pathOrUrl ?? "")
  const at = text.indexOf("?")
  const shownRows: ApikerPathParam[] = req.path !== undefined || at < 0 ? rows : text.slice(at + 1).split("&").map((seg) => {
    const eq = seg.indexOf("=")
    const value = eq < 0 ? null : seg.slice(eq + 1)
    return { name: eq < 0 ? seg : seg.slice(0, eq), value, isPlaceholder: value !== null && /^\{\{[^{}]+\}\}$/.test(value) }
  })
  return { pathOrUrl: text, path: setting === "fields" && at >= 0 ? text.slice(0, at) : text, params: shownRows }
}

const environment: ApikerEnvironment = {
  id: "e1", moduleId: "m1", name: "dev", baseUrl: "https://dev.example", headers: [], isDefault: true,
  createdAt: "2026-12-01T00:00:00Z", updatedAt: "2026-12-01T00:00:00Z",
}

function renderFields(stored: string, onPathSave = vi.fn(), setting: ApikerQueryInPath = "fields") {
  const step: ApikerStep = { method: "GET", pathOrUrl: stored, body: null, bodyType: null, formFields: null }
  render(
    <RequestPanel
      caption="x"
      step={step}
      environment={environment}
      inputs={emptyInputs(step.body, step)}
      sending={false}
      onChange={() => {}}
      onSend={() => {}}
      onPathSave={onPathSave}
      queryInPath={setting}
      onQueryInPathChange={() => {}}
    />,
  )
  return onPathSave
}

afterEach(() => { vi.restoreAllMocks() })

describe("RequestPanel path view", () => {
  it("blur shows the query as rows and keeps Save", async () => {
    vi.spyOn(apikerApi, "pathView").mockImplementation(async (req) => serverView(req, "fields"))
    renderFields("/v1/ping?page=2")
    const input = await screen.findByLabelText("Stored path") as HTMLInputElement
    await waitFor(() => expect(input.value).toBe("/v1/ping"))

    fireEvent.change(input, { target: { value: "/v1/ping?page=3" } })
    fireEvent.blur(input)

    await waitFor(() => expect((screen.getByLabelText("page value") as HTMLInputElement).value).toBe("3"))
    expect(input.value).toBe("/v1/ping")
    expect(screen.getByRole("button", { name: "Save" })).toBeTruthy()
  })

  it("Cancel restores the stored path and hides Save", async () => {
    vi.spyOn(apikerApi, "pathView").mockImplementation(async (req) => serverView(req, "fields"))
    renderFields("/v1/ping?page=2")
    const input = await screen.findByLabelText("Stored path") as HTMLInputElement
    await waitFor(() => expect(input.value).toBe("/v1/ping"))

    fireEvent.change(input, { target: { value: "/v2/ping" } })
    fireEvent.blur(input)
    await screen.findByRole("button", { name: "Save" })
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    expect(input.value).toBe("/v1/ping")
    expect((screen.getByLabelText("page value") as HTMLInputElement).value).toBe("2")
    expect(screen.queryByRole("button", { name: "Save" })).toBeNull()
  })

  it("a Cancel click that also blurs ends on the stored path even when the blur answer arrives later", async () => {
    let answer: (view: ApikerPathView) => void = () => {}
    vi.spyOn(apikerApi, "pathView").mockImplementation((req) => {
      if (req.pathOrUrl === "/v2/ping") return new Promise<ApikerPathView>((resolve) => { answer = resolve })
      return Promise.resolve(serverView(req, "fields"))
    })
    renderFields("/v1/ping?page=2")
    const input = await screen.findByLabelText("Stored path") as HTMLInputElement
    await waitFor(() => expect(input.value).toBe("/v1/ping"))

    fireEvent.change(input, { target: { value: "/v2/ping" } })
    fireEvent.blur(input)
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))
    await act(async () => { answer(serverView({ pathOrUrl: "/v2/ping" }, "fields")) })

    expect(input.value).toBe("/v1/ping")
    expect(screen.queryByRole("button", { name: "Save" })).toBeNull()
  })

  it("a row edit keeps Save and Save sends the full path", async () => {
    vi.spyOn(apikerApi, "pathView").mockImplementation(async (req) => serverView(req, "fields"))
    const onPathSave = renderFields("/v1/ping?page=2")
    const input = await screen.findByLabelText("Stored path") as HTMLInputElement
    await waitFor(() => expect(input.value).toBe("/v1/ping"))

    const value = await screen.findByLabelText("page value") as HTMLInputElement
    fireEvent.change(value, { target: { value: "3" } })
    fireEvent.blur(value)

    await waitFor(() => expect(screen.getByRole("button", { name: "Save" })).toBeTruthy())
    fireEvent.click(screen.getByRole("button", { name: "Save" }))
    expect(onPathSave).toHaveBeenCalledWith("/v1/ping?page=3", "GET")
  })
})
