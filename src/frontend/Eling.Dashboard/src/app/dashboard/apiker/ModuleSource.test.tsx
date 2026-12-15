import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it } from "vitest"

import type { ApikerSpecSource } from "./apiker-client"
import { ModuleSource } from "./ModuleSource"

const spec = (id: string, title: string, url: string, operationCount: number): ApikerSpecSource => ({
  id,
  moduleId: "m1",
  kind: "url",
  url,
  originalFileName: null,
  title,
  version: "v1",
  operationCount,
  sortOrder: 0,
  scheduleEnabled: false,
  intervalMinutes: null,
  nextRunAt: null,
  lastRunAt: null,
  lastStatus: "ok",
  lastError: null,
})

describe("ModuleSource", () => {
  it("shows each source's URL inline and opens the detail editor on click", () => {
    render(
      <ModuleSource
        moduleId="m1"
        moduleName="M"
        specs={[
          spec("s1", "First API", "https://one.example.com/openapi.json", 226),
          spec("s2", "Second API", "https://two.example.com/openapi.json", 12),
        ]}
        onChanged={async () => {}}
        onDirtyChange={() => {}}
      />,
    )

    // The URL is readable in the row, not only in its tooltip.
    const row = screen.getByText("First API").closest("button")!
    expect(row.textContent).toContain("https://one.example.com/openapi.json")
    expect(row.textContent).toContain("226 ops")

    fireEvent.click(screen.getByText("Second API"))
    expect(screen.getByDisplayValue("https://two.example.com/openapi.json")).toBeTruthy()
  })
})
