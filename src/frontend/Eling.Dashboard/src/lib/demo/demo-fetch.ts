import { demoRead, demoRefuse } from "@/lib/demo/demo-router"
import { DEMO_ROUTES } from "@/lib/demo/demo-routes"

/** The demo's one door for API reads: sample data, no network. Writes are refused. */
export async function demoFetch<T>(path: string, init?: RequestInit): Promise<T> {
  const method = (init?.method ?? "GET").toUpperCase()
  if (method !== "GET" && method !== "HEAD") demoRefuse()
  return demoRead(path, DEMO_ROUTES) as T
}
