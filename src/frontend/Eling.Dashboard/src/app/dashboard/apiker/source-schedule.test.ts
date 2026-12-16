import { describe, expect, it } from "vitest"

import type { ApikerSpecSource } from "./apiker-client"
import { effectiveSchedule, MIN_SCHEDULE_MINUTES } from "./source-schedule"

const source = (id: string, overrides: Partial<ApikerSpecSource> = {}): ApikerSpecSource => ({
  id,
  moduleId: "m1",
  kind: "url",
  url: `https://${id}.example.com/openapi.json`,
  originalFileName: null,
  title: id,
  version: null,
  nameOverride: null,
  operationCount: 1,
  sortOrder: 0,
  scheduleEnabled: false,
  intervalMinutes: null,
  nextRunAt: null,
  lastRunAt: null,
  lastStatus: null,
  lastError: null,
  ...overrides,
})

describe("effectiveSchedule", () => {
  it("is off at the minimum with no sources", () => {
    expect(effectiveSchedule([])).toEqual({ enabled: false, intervalMinutes: MIN_SCHEDULE_MINUTES })
  })

  it("turns on with the first enabled source's interval when old sources disagree", () => {
    expect(effectiveSchedule([
      source("a", { intervalMinutes: 120 }),
      source("b", { scheduleEnabled: true, intervalMinutes: 90 }),
      source("c", { scheduleEnabled: true, intervalMinutes: 180 }),
    ])).toEqual({ enabled: true, intervalMinutes: 90 })
  })

  it("keeps the stored interval while off, for the next enable", () => {
    expect(effectiveSchedule([source("a", { intervalMinutes: 120 })])).toEqual({ enabled: false, intervalMinutes: 120 })
  })

  it("ignores file sources", () => {
    expect(effectiveSchedule([source("f", { kind: "file", scheduleEnabled: true, intervalMinutes: 30 })]))
      .toEqual({ enabled: false, intervalMinutes: 60 })
  })

  it("raises an interval below the minimum", () => {
    expect(effectiveSchedule([source("a", { scheduleEnabled: true, intervalMinutes: 5 })]).intervalMinutes).toBe(60)
  })
})
