import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { ResponsePanel } from "./ResponsePanel"

// Monaco cannot run in jsdom; the tab wiring is what this test pins.
vi.mock("./CodeEditor", () => ({
  CodeEditor: ({ value, label }: { value: string; label: string }) =>
    <pre aria-label={label}>{value}</pre>,
}))

// The binary viewer has its own test; here only the wiring from the run result matters.
vi.mock("./BinaryResponseBody", () => ({
  BinaryResponseBody: ({ bodyBase64 }: { bodyBase64: string }) =>
    <pre aria-label="binary body">{bodyBase64}</pre>,
}))

const success = {
  ok: true, statusCode: 200, reasonPhrase: "OK", headers: { "content-type": "application/json" },
  body: "{}", isBinary: false, bodyTruncated: false, timedOut: false, durationMs: 5,
  redirectLimitExceeded: false, error: null,
}

describe("ResponsePanel", () => {
  it("offers the Actual request tab beside Body and Headers", () => {
    render(<ResponsePanel result={success} curl={"curl -X GET 'https://x/y'"} />)

    expect(screen.getByRole("tab", { name: "Body" })).toBeTruthy()
    expect(screen.getByRole("tab", { name: /Headers/ })).toBeTruthy()
    fireEvent.click(screen.getByRole("tab", { name: "Actual request" }))
    expect(screen.getByLabelText("Actual request curl").textContent).toContain("curl -X GET 'https://x/y'")
  })

  it("keeps the Actual request tab on a failed run", () => {
    render(
      <ResponsePanel
        result={{ ...success, ok: false, statusCode: 0, error: "Connection refused" }}
        curl={"curl -X POST 'https://x/y'"}
      />,
    )

    expect(screen.getByText("Connection refused")).toBeTruthy()
    fireEvent.click(screen.getByRole("tab", { name: "Actual request" }))
    expect(screen.getByLabelText("Actual request curl").textContent).toContain("curl -X POST")
  })

  it("shows no curl tab when there is no sent request to show", () => {
    render(<ResponsePanel result={success} />)

    expect(screen.queryByRole("tab", { name: "Actual request" })).toBeNull()
  })

  it("shows the binary body through the binary viewer when the run carries its bytes", () => {
    render(<ResponsePanel result={{ ...success, isBinary: true, body: null, bodyBase64: "AP8=" }} />)

    expect(screen.getByLabelText("binary body").textContent).toBe("AP8=")
  })

  it("keeps the plain note for a binary body without bytes", () => {
    render(<ResponsePanel result={{ ...success, isBinary: true, body: null }} />)

    expect(screen.getByText("Binary body, not shown.")).toBeTruthy()
  })

  it("keeps a text response in the editor", () => {
    render(<ResponsePanel result={success} />)

    expect(screen.getByLabelText("Response body").textContent).toBe("{}")
    expect(screen.queryByLabelText("binary body")).toBeNull()
  })
})
