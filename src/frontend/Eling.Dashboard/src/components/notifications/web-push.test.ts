import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { subscribeToPush, unsubscribeFromPush, urlBase64ToUint8Array } from "./web-push"

const envelope = (data: unknown) => ({
  ok: true,
  status: 200,
  text: async () => JSON.stringify({ code: "ok", message: "ok", data }),
})

/** `pushSupported` reads `window` properties, so stubs must land on the window. */
const stubWindow = (key: string, value: unknown) =>
  Object.defineProperty(window, key, { configurable: true, value })

const subscription = {
  endpoint: "https://push.example/browser-1",
  toJSON: () => ({
    endpoint: "https://push.example/browser-1",
    keys: { p256dh: "p256dh-key", auth: "auth-secret" },
  }),
  unsubscribe: vi.fn(async () => true),
}

const registration = {
  pushManager: {
    getSubscription: vi.fn(async (): Promise<unknown> => null),
    subscribe: vi.fn(async () => subscription),
  },
}

let fetchMock: ReturnType<typeof vi.fn>

const stubServiceWorker = (ready: Promise<unknown> = Promise.resolve(registration)) =>
  Object.defineProperty(navigator, "serviceWorker", {
    configurable: true,
    value: {
      register: vi.fn(async () => registration),
      getRegistration: vi.fn(async () => registration),
      ready,
    },
  })

describe("urlBase64ToUint8Array", () => {
  it("decodes url-safe base64 with padding dropped", () => {
    expect(Array.from(urlBase64ToUint8Array("aGVsbG8"))).toEqual(
      Array.from(new TextEncoder().encode("hello"))
    )
  })

  it("maps the - and _ alphabet", () => {
    expect(Array.from(urlBase64ToUint8Array("-_8"))).toEqual([251, 255])
  })
})

describe("subscribeToPush", () => {
  beforeEach(() => {
    vi.clearAllMocks()
    stubWindow("PushManager", class {})
    stubWindow("Notification", { requestPermission: vi.fn(async () => "granted") })
    stubServiceWorker()
    fetchMock = vi.fn(async (input: RequestInfo | URL) =>
      String(input).includes("/api/notifications/push/config")
        ? envelope({ enabled: true, publicKey: "aGVsbG8", subject: "mailto:test@localhost" })
        : envelope(null)
    )
    vi.stubGlobal("fetch", fetchMock)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it("registers the worker without letting it be HTTP-cached", async () => {
    await subscribeToPush()

    expect(navigator.serviceWorker.register).toHaveBeenCalledWith("/sw.js", {
      updateViaCache: "none",
    })
  })

  it("posts the subscription once the worker is active", async () => {
    const result = await subscribeToPush()

    expect(result).toEqual({ ok: true })
    expect(registration.pushManager.subscribe).toHaveBeenCalledTimes(1)
    const subscribeCall = fetchMock.mock.calls.find(([url]) =>
      String(url).includes("/api/notifications/push/subscribe")
    )
    expect(subscribeCall).toBeTruthy()
    expect(JSON.parse(String(subscribeCall![1]!.body))).toMatchObject({
      endpoint: "https://push.example/browser-1",
      keys: { p256dh: "p256dh-key", auth: "auth-secret" },
    })
  })

  it("does not subscribe when permission is denied", async () => {
    stubWindow("Notification", { requestPermission: vi.fn(async () => "denied") })

    const result = await subscribeToPush()

    expect(result).toEqual({ ok: false, reason: "denied" })
    expect(registration.pushManager.subscribe).not.toHaveBeenCalled()
    expect(
      fetchMock.mock.calls.some(([url]) => String(url).includes("/api/notifications/push/subscribe"))
    ).toBe(false)
  })

  it("reports an error when the worker never becomes active", async () => {
    vi.useFakeTimers()
    try {
      stubServiceWorker(new Promise(() => {}))

      const pending = subscribeToPush()
      await vi.advanceTimersByTimeAsync(10_000)

      expect(await pending).toMatchObject({ ok: false, reason: "error" })
      expect(registration.pushManager.subscribe).not.toHaveBeenCalled()
    } finally {
      vi.useRealTimers()
    }
  })

  it("reports unsupported when the backend has push disabled", async () => {
    fetchMock.mockImplementation(async () => envelope({ enabled: false, publicKey: null, subject: "" }))

    const result = await subscribeToPush()

    expect(result).toMatchObject({ ok: false, reason: "unsupported" })
    expect(registration.pushManager.subscribe).not.toHaveBeenCalled()
  })
})

describe("unsubscribeFromPush", () => {
  let fetchMockLocal: ReturnType<typeof vi.fn>

  beforeEach(() => {
    vi.clearAllMocks()
    stubWindow("PushManager", class {})
    stubWindow("Notification", { requestPermission: vi.fn(async () => "granted") })
    stubServiceWorker()
    fetchMockLocal = vi.fn(async () => envelope(null))
    vi.stubGlobal("fetch", fetchMockLocal)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it("drops the browser subscription and posts its endpoint", async () => {
    registration.pushManager.getSubscription.mockResolvedValueOnce(subscription)

    const result = await unsubscribeFromPush()

    expect(result).toBe(true)
    expect(subscription.unsubscribe).toHaveBeenCalledTimes(1)
    const unsubscribeCall = fetchMockLocal.mock.calls.find(([url]) =>
      String(url).includes("/api/notifications/push/unsubscribe")
    )
    expect(unsubscribeCall).toBeTruthy()
    expect(JSON.parse(String(unsubscribeCall![1]!.body))).toEqual({
      endpoint: "https://push.example/browser-1",
    })
  })
})
