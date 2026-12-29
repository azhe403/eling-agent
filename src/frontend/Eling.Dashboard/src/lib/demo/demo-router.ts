import { ApiError } from "@/lib/api"
import { DEMO_WRITE_NOTE } from "@/lib/demo/demo-mode"

/** One sample route: a path pattern and the envelope data it answers with. */
export type DemoRoute = {
  pattern: RegExp
  respond: (match: RegExpMatchArray, query: URLSearchParams) => unknown
}

/** Answers a read from the first matching route; a path with no sample is a 404 the page can show. */
export function demoRead(path: string, routes: DemoRoute[]): unknown {
  const url = new URL(path, "http://demo.invalid")
  for (const route of routes) {
    const match = url.pathname.match(route.pattern)
    if (match) return route.respond(match, url.searchParams)
  }
  throw new ApiError(404, "not_in_demo", "This view has no sample data in the demo.")
}

/** Every write is refused with the same plain note. */
export function demoRefuse(): never {
  throw new ApiError(403, "demo_read_only", DEMO_WRITE_NOTE)
}
