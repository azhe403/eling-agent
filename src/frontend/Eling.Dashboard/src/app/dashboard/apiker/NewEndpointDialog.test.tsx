import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { NewEndpointDialog } from "./NewEndpointDialog"

const renderDialog = (urlSourceActive: boolean, onCreate = vi.fn().mockResolvedValue(undefined)) => {
  render(
    <NewEndpointDialog
      moduleName="Orders"
      folder={null}
      urlSourceActive={urlSourceActive}
      failure={null}
      onCreate={onCreate}
      onClose={() => {}}
    />,
  )
  return onCreate
}

describe("NewEndpointDialog", () => {
  it("warns that a manual endpoint is detached from a URL source", () => {
    renderDialog(true)

    expect(screen.getByText(/linked to an OpenAPI URL source/)).toBeTruthy()
    expect(screen.getByText(/detached/)).toBeTruthy()
  })

  it("shows no warning without a URL source", () => {
    renderDialog(false)

    expect(screen.queryByText(/linked to an OpenAPI URL source/)).toBeNull()
    expect(screen.queryByText(/detached/)).toBeNull()
  })

  it("creates the endpoint with the chosen method, path and name", () => {
    const onCreate = renderDialog(false)

    fireEvent.change(screen.getByLabelText("Path"), { target: { value: " /v1/orders " } })
    fireEvent.change(screen.getByLabelText("Name (optional)"), { target: { value: "list" } })
    fireEvent.click(screen.getByRole("button", { name: "Add endpoint" }))

    expect(onCreate).toHaveBeenCalledWith("GET", "/v1/orders", "list")
  })

  it("refuses a blank path without calling the API", () => {
    const onCreate = renderDialog(false)

    fireEvent.click(screen.getByRole("button", { name: "Add endpoint" }))

    expect(onCreate).not.toHaveBeenCalled()
    expect(screen.getByText("Enter a path")).toBeTruthy()
  })
})
