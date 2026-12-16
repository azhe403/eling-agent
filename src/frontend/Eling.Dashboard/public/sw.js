/* Eling dashboard service worker: browser push for attention notifications.
 *
 * Served from /sw.js, so its scope covers the whole dashboard. The push
 * payload is only a hint - the notification center remains the source of
 * truth - so a malformed payload still shows a generic notification instead
 * of being dropped silently.
 */

self.addEventListener("push", (event) => {
  event.waitUntil(
    (async () => {
      let payload = {}
      try {
        payload = event.data ? event.data.json() : {}
      } catch (error) {
        console.warn("[sw] push payload was not JSON", error)
      }

      // A focused dashboard tab already received this entry over SSE; a push
      // on top of it would show the same thing twice.
      const clients = await self.clients.matchAll({ type: "window", includeUncontrolled: true })
      if (clients.some((client) => client.focused)) return

      await self.registration.showNotification(payload.title || "Eling", {
        body: payload.body || "",
        tag: payload.id || undefined,
        data: { link: payload.link || "/dashboard" },
      })
    })()
  )
})

self.addEventListener("notificationclick", (event) => {
  event.notification.close()
  const link = (event.notification.data && event.notification.data.link) || "/dashboard"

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
