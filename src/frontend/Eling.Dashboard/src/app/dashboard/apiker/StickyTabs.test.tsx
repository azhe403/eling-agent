import { render, screen } from "@testing-library/react"
import { describe, expect, it } from "vitest"

import { Tabs } from "@/components/ui/tabs"

import { EndpointTabList } from "./EndpointTabList"
import { PresetTabRow } from "./PresetTabRow"

const noop = () => {}

// jsdom cannot compute sticky offsets, so the requirement is pinned on the
// classes: both strips stick, the request row at the top and the preset row
// right under its 2.5rem height, with solid backgrounds and ordered depth.
describe("sticky tab strips", () => {
  it("sticks the request tab strip at the top", () => {
    render(
      <Tabs value="req-1">
        <EndpointTabList
          tabs={[{ id: "req-1", name: "GET /x" }]}
          activeId="req-1"
          runningIds={new Set()}
          onClose={noop}
        />
      </Tabs>,
    )

    const strip = screen.getByRole("tablist", { name: "Open endpoints" })
    expect(strip.className).toContain("sticky")
    expect(strip.className).toContain("top-0")
    expect(strip.className).toContain("bg-background")
    expect(strip.className).toContain("z-30")
  })

  it("sticks the preset sub tabs right under the request strip", () => {
    render(
      <PresetTabRow
        subTabs={[{ id: "preset-1", name: "prod", moduleId: null, parentId: "req-1" }]}
        activeId={null}
        runningIds={new Set()}
        requestRunning={false}
        onSelect={noop}
        onClose={noop}
      />,
    )

    const strip = screen.getByRole("tablist", { name: "Preset tabs" })
    expect(strip.className).toContain("sticky")
    expect(strip.className).toContain("top-10")
    expect(strip.className).toContain("bg-muted")
    expect(strip.className).not.toContain("bg-muted/")
    expect(strip.className).toContain("z-20")
  })

  it("renders no preset strip without sub tabs", () => {
    render(
      <PresetTabRow
        subTabs={[]}
        activeId={null}
        runningIds={new Set()}
        requestRunning={false}
        onSelect={noop}
        onClose={noop}
      />,
    )

    expect(screen.queryByRole("tablist", { name: "Preset tabs" })).toBeNull()
  })
})
