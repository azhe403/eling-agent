import { fireEvent, render, screen } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { DateRangePicker } from "./date-range-picker"

describe("DateRangePicker", () => {
  const previousZone = process.env.TZ

  beforeEach(() => {
    process.env.TZ = "Asia/Jakarta"
  })

  afterEach(() => {
    if (previousZone === undefined) delete process.env.TZ
    else process.env.TZ = previousZone
  })

  it("covers whole days in the local time zone", async () => {
    const onChange = vi.fn()
    render(<DateRangePicker from="2026-12-18T05:00:00.000Z" to="2026-12-25T05:00:00.000Z" onChange={onChange} />)
    fireEvent.click(screen.getByRole("button", { name: /2026/ }))

    fireEvent.click(await screen.findByRole("button", { name: /December 15/ }))

    // 00:00 on the 15th and 23:59:59.999 on the 25th in UTC+7.
    expect(onChange).toHaveBeenCalledExactlyOnceWith("2026-12-14T17:00:00.000Z", "2026-12-25T16:59:59.999Z")
  })
})
