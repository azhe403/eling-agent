import { render, screen } from "@testing-library/react"
import { describe, expect, it } from "vitest"

import { PresetTabRow } from "./PresetTabRow"

describe("PresetTabRow", () => {
  it("renders no strip without preset sub tabs", () => {
    render(
      <PresetTabRow
        subTabs={[]}
        activeId={null}
        runningIds={new Set()}
        requestRunning={false}
        onSelect={() => {}}
        onClose={() => {}}
      />,
    )

    expect(screen.queryByRole("tablist", { name: "Preset tabs" })).toBeNull()
  })

  it("keeps the Curl view out of the request strip", () => {
    render(
      <PresetTabRow
        subTabs={[{ id: "preset-1", name: "prod", moduleId: null, parentId: "req-1" }]}
        activeId={null}
        runningIds={new Set()}
        requestRunning={false}
        onSelect={() => {}}
        onClose={() => {}}
      />,
    )

    expect(screen.getByRole("tab", { name: "Request" })).toBeTruthy()
    expect(screen.queryByRole("tab", { name: /curl/i })).toBeNull()
  })
})
