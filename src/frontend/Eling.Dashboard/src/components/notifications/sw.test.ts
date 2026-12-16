import { readFileSync } from "node:fs"
import path from "node:path"
import { afterEach, describe, expect, it, vi } from "vitest"

/**
 * Behavioural tests for the service worker source. sw.js is plain worker
 * script, so it is evaluated with a fake `self` and its recorded listeners are
 * driven directly - no browser needed for everything except the real push
 * service round-trip, which only a live browser can do.
 */
type Listener = (event: Record<string, unknown>) => void

interface Harness {
  listeners: Map<string, Listener>
  shown: Array<{ title: string; options: Record<string, unknown> }>
  subscribe: ReturnType<typeof vi.fn>
  fetchMock: ReturnType<typeof vi.fn>
  matchAll: ReturnType<typeof vi.fn>
  openWindow: ReturnType<typeof vi.fn>
}

function loadServiceWorker(): Harness {
  const listeners = new Map<string, Listener>()
  const shown: Array<{ title: string; options: Record<string, unknown> }> = []
  const subscribe = vi.fn(async () => ({
    endpoint: "https://push.example/new",
    toJSON: () => ({
      endpoint: "https://push.example/new",
      keys: { p256dh: "new-key", auth: "new-auth" },
    }),
  }))
  const matchAll = vi.fn(async (): Promise<unknown[]> => [])
  const openWindow = vi.fn(async () => null)
  const fetchMock = vi.fn(async (url: string) =>
    String(url).includes("/push/config")
      ? { json: async () => ({ data: { enabled: true, publicKey: "aGVsbG8", subject: "mailto:t@localhost" } }) }
      : { json: async () => ({}) }
  )
  vi.stubGlobal("fetch", fetchMock)

  const self = {
    addEventListener: (name: string, listener: Listener) => listeners.set(name, listener),
    registration: {
      showNotification: vi.fn(async (title: string, options: Record<string, unknown>) => {
        shown.push({ title, options })
      }),
      pushManager: { subscribe },
    },
    clients: { matchAll, openWindow },
  }

  const source = readFileSync(path.resolve(process.cwd(), "public/sw.js"), "utf8")
  new Function("self", source)(self)
  return { listeners, shown, subscribe, fetchMock, matchAll, openWindow }
}

async function dispatch(harness: Harness, name: string, event: Record<string, unknown>): Promise<void> {
  let waited: Promise<unknown> = Promise.resolve()
  harness.listeners.get(name)!({
    ...event,
    waitUntil: (promise: Promise<unknown>) => {
      waited = promise
    },
  })
  await waited
}

describe("service worker push", () => {
  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it("shows the notification from the payload", async () => {
    const harness = loadServiceWorker()

    await dispatch(harness, "push", {
      data: {
        json: () => ({
          id: "entry-1",
          title: "Approval waiting",
          body: "A tool wants to run.",
          link: "/dashboard/approvals",
        }),
      },
    })

    expect(harness.shown).toHaveLength(1)
    expect(harness.shown[0].title).toBe("Approval waiting")
    expect(harness.shown[0].options).toMatchObject({
      body: "A tool wants to run.",
      tag: "entry-1",
      data: { link: "/dashboard/approvals" },
    })
  })

  it("shows a notification even while a dashboard client has focus", async () => {
    const harness = loadServiceWorker()
    harness.matchAll.mockResolvedValueOnce([{ focused: true, visibilityState: "visible" }])

    await dispatch(harness, "push", {
      data: { json: () => ({ id: "entry-1", title: "Test", body: "B" }) },
    })

    expect(harness.shown).toHaveLength(1)
  })

  it("still shows a generic notification for a malformed payload", async () => {
    const harness = loadServiceWorker()

    await dispatch(harness, "push", {
      data: {
        json: () => {
          throw new Error("not json")
        },
      },
    })

    expect(harness.shown).toHaveLength(1)
    expect(harness.shown[0].title).toBe("Eling")
    expect(harness.shown[0].options).toMatchObject({ data: { link: "/dashboard" } })
  })

  it("focuses an existing client and navigates it on click", async () => {
    const harness = loadServiceWorker()
    const focus = vi.fn()
    const navigate = vi.fn()
    harness.matchAll.mockResolvedValueOnce([{ focus, navigate }])

    await dispatch(harness, "notificationclick", {
      notification: { close: vi.fn(), data: { link: "/dashboard/approvals" } },
    })

    expect(navigate).toHaveBeenCalledWith("/dashboard/approvals")
    expect(focus).toHaveBeenCalled()
  })

  it("opens a window when no client exists", async () => {
    const harness = loadServiceWorker()
    harness.matchAll.mockResolvedValueOnce([])

    await dispatch(harness, "notificationclick", {
      notification: { close: vi.fn(), data: {} },
    })

    expect(harness.openWindow).toHaveBeenCalledWith("/dashboard")
  })

  it("renews the subscription and re-posts it when the browser rotates it", async () => {
    const harness = loadServiceWorker()

    await dispatch(harness, "pushsubscriptionchange", {
      oldSubscription: { endpoint: "https://push.example/old" },
    })

    expect(harness.subscribe).toHaveBeenCalledTimes(1)
    expect(Array.from(harness.subscribe.mock.calls[0][0].applicationServerKey as Uint8Array)).toEqual(
      Array.from(new TextEncoder().encode("hello"))
    )

    const urls = harness.fetchMock.mock.calls.map(([url]) => String(url))
    expect(urls).toContain("/api/notifications/push/unsubscribe")
    expect(urls).toContain("/api/notifications/push/subscribe")

    const subscribeCall = harness.fetchMock.mock.calls.find(
      ([url]) => String(url) === "/api/notifications/push/subscribe"
    )
    expect(JSON.parse(String(subscribeCall![1]!.body))).toMatchObject({
      endpoint: "https://push.example/new",
      keys: { p256dh: "new-key", auth: "new-auth" },
    })
  })
})
