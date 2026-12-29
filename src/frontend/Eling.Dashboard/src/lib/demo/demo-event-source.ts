/** Stands in for EventSource in demo mode: it never connects and stays CLOSED. */
export class DemoEventSource extends EventTarget {
  readonly CONNECTING = 0
  readonly OPEN = 1
  readonly CLOSED = 2
  readonly readyState = 2
  readonly url: string
  readonly withCredentials = false
  onopen: ((event: Event) => void) | null = null
  onmessage: ((event: MessageEvent) => void) | null = null
  onerror: ((event: Event) => void) | null = null

  constructor(url: string) {
    super()
    this.url = url
  }

  close(): void {
    // Nothing is open, so nothing to close.
  }
}
