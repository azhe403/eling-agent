import type { DemoRoute } from "@/lib/demo/demo-router"
import { CORE_ROUTES } from "@/lib/demo/fixtures/core"
import { PAGE_ROUTES } from "@/lib/demo/fixtures/pages"

/** Every sample read the demo answers, in match order. */
export const DEMO_ROUTES: DemoRoute[] = [...CORE_ROUTES, ...PAGE_ROUTES]
