import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { ApikerEnvironment } from "./apiker-client"
import { EnvironmentForm } from "./EnvironmentForm"

const environment: ApikerEnvironment = {
  id: "e1",
  moduleId: "m1",
  name: "dev",
  baseUrl: "https://api.example.com",
  headers: [],
  isDefault: true,
  createdAt: "2026-12-01T00:00:00Z",
  updatedAt: "2026-12-01T00:00:00Z",
}

describe("EnvironmentForm", () => {
  it("cancels edits back to the stored environment without saving", () => {
    const onSave = vi.fn()
    const onDirtyChange = vi.fn()
    render(
      <EnvironmentForm
        idPrefix="env"
        environment={environment}
        isFirst={true}
        busy={false}
        failure={null}
        onDirtyChange={onDirtyChange}
        onSave={onSave}
      />,
    )

    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "prod" } })
    fireEvent.change(screen.getByLabelText("Base URL"), { target: { value: "https://prod.example.com" } })

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    expect((screen.getByLabelText("Name") as HTMLInputElement).value).toBe("dev")
    expect((screen.getByLabelText("Base URL") as HTMLInputElement).value).toBe("https://api.example.com")
    expect(onDirtyChange).toHaveBeenLastCalledWith(false)
    expect(onSave).not.toHaveBeenCalled()
  })
})
