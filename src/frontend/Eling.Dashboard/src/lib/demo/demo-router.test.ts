import { describe, expect, it } from "vitest"
import { ApiError } from "@/lib/api"
import { DEMO_MODE } from "@/lib/demo/demo-mode"
import { demoFetch } from "@/lib/demo/demo-fetch"
import { DEMO_ROUTES } from "@/lib/demo/demo-routes"
import { demoRead } from "@/lib/demo/demo-router"

/** Every read a sidebar page makes when it opens, as the page builds it. */
const MOUNT_READS = [
  "/api/health",
  "/api/system/identity",
  "/api/notifications?limit=50",
  "/api/update/status",
  "/api/stats/memories",
  "/api/aggregated/memories?limit=8",
  "/api/audit/changes?from=x&to=y&limit=8",
  "/api/coordinator/runtimes?includeRegistered=true&allProcesses=true",
  "/api/coordinator/projects/codebase-statuses",
  "/api/coordinator/workspaces?group=flat",
  "/api/coordinator/workspaces/expanded",
  "/api/databases/",
  "/api/tools/",
  "/api/judge/config",
  "/api/codebase/status?scope=all",
  "/api/commit-lease/active?scope=all",
  "/api/project/scopes",
  "/api/global/memories?limit=50",
  "/api/project/memories?projectRoot=x",
  "/api/skills?page=1",
  "/api/skills/store/installed",
  "/api/docs?kind=all",
  "/api/audit/filters?trail=all",
  "/api/audit/access?limit=50",
  "/api/logs?stream=backend",
  "/api/logs/read?file=backend.log",
  "/api/logs/config",
  "/api/db/sql-files",
  "/api/db-approvals",
  "/api/db-approvals/settings",
  "/api/shell/config",
  "/api/shell/jobs?sort=name",
  "/api/apiker/tree?sort=name&order=asc",
  "/api/apiker/modules",
  "/api/apiker/approvals",
  "/api/apiker/auto-allow",
  "/api/apiker/inputs",
  "/api/apiker/scratchpad",
  "/api/apiker/scratchpad/folders",
  "/api/apiker/presets",
  "/api/agent/provider/profiles",
  "/api/data-backup/status",
  "/api/data-backup/log?limit=30",
]

describe("demo sample data", () => {
  it("is off unless the build sets NEXT_PUBLIC_ELING_DEMO=1", () => {
    expect(DEMO_MODE).toBe(false)
  })

  it.each(MOUNT_READS)("answers the sidebar read %s without an error", (path) => {
    expect(() => demoRead(path, DEMO_ROUTES)).not.toThrow()
  })

  it("answers an unknown read with a not-in-demo error the page can show", () => {
    expect(() => demoRead("/api/no-such-thing", DEMO_ROUTES)).toThrow(ApiError)
  })

  it("refuses every write with the plain demo note", async () => {
    const error = await demoFetch("/api/skills", { method: "POST" }).catch((reason: unknown) => reason)
    expect(error).toBeInstanceOf(ApiError)
    expect((error as ApiError).code).toBe("demo_read_only")
    expect((error as ApiError).message).toMatch(/not saved/)
  })

  it("answers a GET as sample data with no network call", async () => {
    const data = await demoFetch<{ status: string }>("/api/health")
    expect(data.status).toBe("Healthy")
  })
})
