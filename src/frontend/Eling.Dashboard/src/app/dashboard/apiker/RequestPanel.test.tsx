import { render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { ApikerStep } from "./apiker-client"
import { RequestPanel } from "./RequestPanel"
import { emptyInputs } from "./request-inputs"

// Monaco cannot run in jsdom; the body wiring is what this test pins.
vi.mock("./CodeEditor", () => ({
  CodeEditor: ({ value, label }: { value: string; label: string }) =>
    <pre aria-label={label}>{value}</pre>,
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
})
