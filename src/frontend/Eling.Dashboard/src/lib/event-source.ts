import { DEMO_MODE } from "@/lib/demo/demo-mode"
import { DemoEventSource } from "@/lib/demo/demo-event-source"

/**
 * The one door to a server-sent stream. In demo mode it returns an inert
 * stand-in, so the page never opens a connection to any server.
 */
export function openEventSource(url: string): EventSource {
  if (DEMO_MODE) {
    // The stand-in only implements what the dashboard reads; the cast is the price of EventSource's shape.
    return new DemoEventSource(url) as unknown as EventSource
  }
  return new EventSource(url)
}
