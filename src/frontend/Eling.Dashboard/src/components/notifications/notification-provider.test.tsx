import { act, render, screen } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { DISPLAY_ENABLED_KEY, NotificationProvider } from "./notification-provider"

class FakeEventSource {
  static instances: FakeEventSource[] = []
  notifications: ((event: { data: string }) => void) | null = null
  onopen: (() => void) | null = null
  onerror: (() => void) | null = null
  readyState = 1

  constructor(readonly url: string) {
    FakeEventSource.instances.push(this)
  }

  addEventListener(type: string, listener: (event: { data: string }) => void): void {
    if (type === "notifications") this.notifications = listener
  }

  close(): void {}
}

const frame = JSON.stringify({
  notifications: [
    {
      id: "01a",
      kind: "approval_pending",
      level: "warning",
      title: "Approval waiting",
      message: "A tool wants to run.",
      source: "tool-approval",
      workspace: null,
      link: null,
      targetId: "req-1",
      dedupeKey: null,
      createdAt: "2026-12-14T00:00:00Z",
      readAt: null,
    },
  ],
  unread: 1,
})

describe("NotificationProvider", () => {
  beforeEach(() => {
    FakeEventSource.instances = []
    vi.stubGlobal("EventSource", FakeEventSource)
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => ({
        ok: true,
        status: 200,
        text: async () =>
          JSON.stringify({ code: "ok", message: "ok", data: { notifications: [], unread: 0 } }),
      }))
    )
    window.localStorage.clear()
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  const pushFrame = async () => {
    await act(async () => {
      FakeEventSource.instances.at(-1)!.notifications?.({ data: frame })
    })
  }

  it("does not toast while display is disabled", async () => {
    render(
      <NotificationProvider>
        <div />
      </NotificationProvider>
    )

    await pushFrame()

    expect(screen.queryByText("Approval waiting")).toBeNull()
  })

  it("toasts after the person enables notifications", async () => {
    window.localStorage.setItem(DISPLAY_ENABLED_KEY, "true")
    render(
      <NotificationProvider>
        <div />
      </NotificationProvider>
    )
    await act(async () => {})

    await pushFrame()

    expect(screen.getByText("Approval waiting")).toBeTruthy()
  })
})
