/* Eling dashboard service worker: browser push for attention notifications.
 *
 * Served from /sw.js, so its scope covers the whole dashboard. The push
 * payload is only a hint - the notification center remains the source of
 * truth - so a malformed payload still shows a generic notification instead
 * of being dropped silently.
 */

const FALLBACK_LINK = "/dashboard"

self.addEventListener("push", (event) => {
  event.waitUntil(showPush(event))
})

async function showPush(event) {
  let payload = {}
  try {
    payload = event.data ? event.data.json() : {}
  } catch (error) {
    console.warn("[sw] push payload was not JSON", error)
  }

  // Always show, even while a dashboard tab has focus: Firefox enforces the
  // userVisibleOnly contract (a push that shows nothing can cost the
  // subscription), and the Test button must be visible from the very page that
  // triggers it. The tag replaces a repeated snapshot instead of stacking it.
  await self.registration.showNotification(payload.title || "Eling", {
    body: payload.body || "",
    tag: payload.id || undefined,
    data: { link: payload.link || FALLBACK_LINK },
  })
}

self.addEventListener("notificationclick", (event) => {
  event.notification.close()
  const link = (event.notification.data && event.notification.data.link) || FALLBACK_LINK

  event.waitUntil(
    (async () => {
      const clients = await self.clients.matchAll({ type: "window", includeUncontrolled: true })
      for (const client of clients) {
        if ("focus" in client) {
          if ("navigate" in client) await client.navigate(link)
          return client.focus()
        }
      }

      return self.clients.openWindow(link)
    })()
  )
})

// A browser may expire or rotate the subscription on its own (Firefox does
// after long inactivity or a push-service change). Without re-subscribing and
// re-posting it, the stored endpoint stays dead and every later push is lost.
self.addEventListener("pushsubscriptionchange", (event) => {
  event.waitUntil(resubscribe(event.oldSubscription))
})

async function resubscribe(oldSubscription) {
  try {
    const response = await fetch("/api/notifications/push/config")
    const config = await response.json()
    const publicKey = config && config.data && config.data.publicKey
    if (!publicKey) return

    const subscription = await self.registration.pushManager.subscribe({
      userVisibleOnly: true,
      applicationServerKey: urlBase64ToUint8Array(publicKey),
    })
    const json = subscription.toJSON()

    if (oldSubscription && oldSubscription.endpoint) {
      await fetch("/api/notifications/push/unsubscribe", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ endpoint: oldSubscription.endpoint }),
      })
    }

    await fetch("/api/notifications/push/subscribe", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        endpoint: subscription.endpoint,
        keys: json.keys,
        label: "service worker renewal",
      }),
    })
  } catch (error) {
    console.warn("[sw] renewing the push subscription failed", error)
  }
}

// VAPID keys are base64url; `pushManager.subscribe` wants raw bytes.
function urlBase64ToUint8Array(base64) {
  const padding = "=".repeat((4 - (base64.length % 4)) % 4)
  const normalized = (base64 + padding).replace(/-/g, "+").replace(/_/g, "/")
  const raw = atob(normalized)
  const bytes = new Uint8Array(raw.length)
  for (let index = 0; index < raw.length; index++) bytes[index] = raw.charCodeAt(index)
  return bytes
}
