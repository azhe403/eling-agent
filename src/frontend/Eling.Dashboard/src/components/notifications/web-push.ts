/**
 * Browser push for the dashboard: the service worker, the subscription and
 * the REST calls around them.
 *
 * Everything here is opt-in and defensive. The dashboard keeps working when
 * the browser has no Push API, when the person denies permission, or when the
 * backend has the channel disabled - each case comes back as a `PushResult`
 * the panel can explain, never as an exception thrown into the provider.
 */
import { DEMO_MODE } from "@/lib/demo/demo-mode"
import { apiFetch } from "@/lib/api"

/** Per-browser opt-in; the subscription itself is the server-side truth. */
export const PUSH_ENABLED_KEY = "eling.notifications.push"

/** One worker for the whole dashboard; its scope is the root it is served from. */
export const SERVICE_WORKER_PATH = "/sw.js"

export interface PushConfig {
  enabled: boolean
  publicKey: string | null
  subject: string
}

export interface PushSendCounts {
  sent: number
  failed: number
  removed: number
}

export type PushResult =
  | { ok: true }
  | { ok: false; reason: "unsupported" | "denied" | "error"; message?: string }

/** True when this browser can subscribe at all. */
export function pushSupported(): boolean {
  // The demo has no backend to hold a subscription, so push is reported unsupported.
  if (DEMO_MODE) return false
  return (
    typeof window !== "undefined" &&
    "serviceWorker" in navigator &&
    "PushManager" in window &&
    "Notification" in window
  )
}

/** VAPID keys are base64url; `pushManager.subscribe` wants raw bytes. */
export function urlBase64ToUint8Array(base64: string): Uint8Array<ArrayBuffer> {
  const padding = "=".repeat((4 - (base64.length % 4)) % 4)
  const normalized = (base64 + padding).replace(/-/g, "+").replace(/_/g, "/")
  const raw = atob(normalized)
  const bytes = new Uint8Array(raw.length)
  for (let index = 0; index < raw.length; index++) bytes[index] = raw.charCodeAt(index)
  return bytes
}

export async function getPushConfig(): Promise<PushConfig> {
  return apiFetch<PushConfig>("/api/notifications/push/config")
}

/**
 * Registers /sw.js once; a second call is cheap because registration is
 * idempotent. `updateViaCache: "none"` keeps a stale worker out of the HTTP
 * cache: an old sw.js without the push listener would swallow every push.
 */
export async function registerPushServiceWorker(): Promise<ServiceWorkerRegistration | null> {
  if (!pushSupported()) return null
  try {
    return await navigator.serviceWorker.register(SERVICE_WORKER_PATH, { updateViaCache: "none" })
  } catch (error) {
    console.warn("[push] service worker registration failed", error)
    return null
  }
}

/**
 * Firefox refuses `pushManager.subscribe` until the worker is active, and a
 * fresh registration is only installing at that point; wait for the active
 * one, but never forever.
 */
async function waitForActiveWorker(): Promise<ServiceWorkerRegistration | null> {
  let timer: ReturnType<typeof setTimeout> | undefined
  try {
    const timeout = new Promise<null>((resolve) => {
      timer = setTimeout(() => resolve(null), 10_000)
    })
    return await Promise.race([navigator.serviceWorker.ready, timeout])
  } catch (error) {
    console.warn("[push] waiting for the service worker failed", error)
    return null
  } finally {
    if (timer) clearTimeout(timer)
  }
}

/**
 * Permission, worker, subscription, backend - in that order, so a denied
 * permission leaves nothing behind on the server or in the browser.
 */
export async function subscribeToPush(): Promise<PushResult> {
  if (!pushSupported()) return { ok: false, reason: "unsupported" }

  let config: PushConfig | null = null
  try {
    config = await getPushConfig()
  } catch (error) {
    console.warn("[push] push config load failed", error)
  }
  if (!config?.enabled || !config.publicKey) {
    return { ok: false, reason: "unsupported", message: "Browser push is not configured on this machine." }
  }

  let permission: NotificationPermission
  try {
    permission = await Notification.requestPermission()
  } catch (error) {
    console.warn("[push] permission request failed", error)
    return { ok: false, reason: "error" }
  }
  if (permission !== "granted") return { ok: false, reason: "denied" }

  const registered = await registerPushServiceWorker()
  if (!registered) return { ok: false, reason: "error" }

  // The active worker, not just the registration: Firefox needs it to subscribe.
  const registration = await waitForActiveWorker()
  if (!registration) {
    return { ok: false, reason: "error", message: "The service worker did not become active." }
  }

  try {
    const subscription =
      (await registration.pushManager.getSubscription()) ??
      (await registration.pushManager.subscribe({
        userVisibleOnly: true,
        applicationServerKey: urlBase64ToUint8Array(config.publicKey),
      }))
    await postSubscription(subscription.toJSON())
    return { ok: true }
  } catch (error) {
    console.warn("[push] subscribe failed", error)
    return { ok: false, reason: "error", message: error instanceof Error ? error.message : undefined }
  }
}

/** Drops the browser subscription first, then the stored one; true when clean. */
export async function unsubscribeFromPush(): Promise<boolean> {
  if (!pushSupported()) return false
  try {
    const registration = await navigator.serviceWorker.getRegistration(SERVICE_WORKER_PATH)
    const subscription = await registration?.pushManager.getSubscription()
    if (!subscription) return true

    const endpoint = subscription.endpoint
    await subscription.unsubscribe()
    await apiFetch<void>("/api/notifications/push/unsubscribe", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ endpoint }),
    })
    return true
  } catch (error) {
    console.warn("[push] unsubscribe failed", error)
    return false
  }
}

/** Whether this browser already holds a subscription (the persisted truth). */
export async function hasPushSubscription(): Promise<boolean> {
  if (!pushSupported()) return false
  try {
    const registration = await navigator.serviceWorker.getRegistration(SERVICE_WORKER_PATH)
    return (await registration?.pushManager.getSubscription()) != null
  } catch (error) {
    console.warn("[push] reading the subscription failed", error)
    return false
  }
}

/** Asks the backend to push a test entry to every stored subscription. */
export async function sendTestPush(): Promise<PushSendCounts> {
  return apiFetch<PushSendCounts>("/api/notifications/push/test", { method: "POST" })
}

async function postSubscription(json: PushSubscriptionJSON | null): Promise<void> {
  const p256dh = json?.keys?.p256dh
  const auth = json?.keys?.auth
  if (!json?.endpoint || !p256dh || !auth) {
    throw new Error("The browser returned an incomplete push subscription.")
  }

  await apiFetch<void>("/api/notifications/push/subscribe", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({
      endpoint: json.endpoint,
      keys: { p256dh, auth },
      label: navigator.userAgent.slice(0, 120),
    }),
  })
}
