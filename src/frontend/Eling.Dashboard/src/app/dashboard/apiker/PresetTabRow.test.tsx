import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { PresetTabRow } from "./PresetTabRow"

describe("PresetTabRow", () => {
  it("offers the Curl tab even without preset sub tabs", () => {
    const onSelectCurl = vi.fn()
    render(
      <PresetTabRow
        subTabs={[]}
        activeId={null}
        runningIds={new Set()}
        requestRunning={false}
        curl={"curl -X GET 'https://x/y'"}
        onSelectCurl={onSelectCurl}
        onSelect={() => {}}
        onClose={() => {}}
      />,
    )

    fireEvent.click(screen.getByRole("tab", { name: /curl/i }))
    expect(onSelectCurl).toHaveBeenCalledOnce()
  })

  it("renders no strip without presets and without a curl", () => {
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
})
