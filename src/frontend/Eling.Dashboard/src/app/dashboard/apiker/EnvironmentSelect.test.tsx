import { render, screen } from "@testing-library/react"
import { describe, expect, it } from "vitest"

import type { ApikerEnvironment } from "./apiker-client"
import { EnvironmentSelect } from "./EnvironmentSelect"

const environment: ApikerEnvironment = {
  id: "e1",
  moduleId: "m1",
  name: "Production",
  baseUrl: "https://api.example.com",
  headers: [],
  isDefault: true,
  createdAt: "2026-12-01T00:00:00Z",
  updatedAt: "2026-12-01T00:00:00Z",
}

const renderSelect = (active: ApikerEnvironment) =>
  render(
    <EnvironmentSelect
      options={[{ environment: active, ownerId: "m1" }]}
      fallback={{ environment: active, ownerId: "m1" }}
      chosen=""
      onChoose={() => {}}
    />,
  )

describe("EnvironmentSelect", () => {
  it("marks the active environment when its mutation guard is on", () => {
    renderSelect({ ...environment, blocksMutations: true })

    expect(screen.getByLabelText("Environment for runs").textContent).toContain("🛡")
  })

  it("shows no guard marker for an unguarded environment", () => {
    renderSelect({ ...environment, blocksMutations: false })

    expect(screen.getByLabelText("Environment for runs").textContent).not.toContain("🛡")
  })
})
