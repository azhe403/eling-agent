import type { DemoRoute } from "@/lib/demo/demo-router"
import type { SkillsListResponse, DocListResponse } from "@/lib/types"
import type { ProviderProfile } from "@/app/dashboard/settings/providers-model"
import { SAMPLE_WORKSPACE_ROOTS } from "@/lib/demo/fixtures/sample-workspaces"

const NOW = "2026-12-29T09:00:00.000Z"
const EARLIER = "2026-12-28T16:30:00.000Z"

const codebaseStatus = {
  scope: "all",
  projectCount: SAMPLE_WORKSPACE_ROOTS.length,
  roots: [...SAMPLE_WORKSPACE_ROOTS],
  files: 709,
  chunks: 5295,
  lastIndexedAt: NOW,
  watcherActive: true,
  dbPath: "/demo/data/codebase.db",
}

const commitLease = {
  checkout: "demo-checkout",
  branch: "main",
  commit_leases: [],
  recently_released: [],
}

const projectScopes = {
  scopes: [
    { root: SAMPLE_WORKSPACE_ROOTS[0], name: "atlas-api", writable: true, hasLiveRuntime: true },
    { root: SAMPLE_WORKSPACE_ROOTS[2], name: "field-notes", writable: true, hasLiveRuntime: false },
  ],
}

const skills: SkillsListResponse = {
  items: [
    {
      id: "demo-skill-review",
      name: "Sample review checklist",
      description: "Sample skill shown in the demo.",
      path: "/demo/skills/review/SKILL.md",
      origin: "local",
      source: null,
      tags: ["review"],
      updatedAt: EARLIER,
    },
    {
      id: "demo-skill-notes",
      name: "Sample note taking",
      description: "Another sample skill for the demo list.",
      path: "/demo/skills/notes/SKILL.md",
      origin: "local",
      source: null,
      tags: ["notes"],
      updatedAt: NOW,
    },
  ],
  metadata: { total: 2, matching: 2, limit: null, offset: null },
}

const docs: DocListResponse = { topics: [], total: 0 }

const auditPage = {
  items: [
    {
      timestamp: NOW,
      trail: "changes",
      category: "memory",
      action: "save",
      actor: "demo-agent",
      source: "sample",
      outcome: "success",
      scope: "project-local",
      projectRoot: SAMPLE_WORKSPACE_ROOTS[0],
      target: "demo-mem-01",
      durationMs: 12,
    },
  ],
  nextCursor: null,
  from: EARLIER,
  to: NOW,
  limit: 50,
}

const logFiles = { files: [{ name: "backend.log", sizeBytes: 2048, lastWriteTimeUtc: NOW }] }

const logRead = {
  file: "backend.log",
  totalLines: 2,
  filteredTotal: 2,
  returned: 2,
  lines: [
    `${NOW} INFO sample line: the demo shows invented log lines only`,
    `${EARLIER} INFO sample line: nothing here is read from a real machine`,
  ],
}

const providers: ProviderProfile[] = []

const dataBackupStatus = {
  settings: {
    remoteUrl: "",
    hasToken: false,
    tokenFromEnvironment: false,
    enabled: false,
    debounceSeconds: 60,
    mirrorDirectory: "/demo/backup",
    isConfigured: false,
  },
  lastRun: { lastSyncAt: null, lastSucceeded: null, lastError: null, lastHeadHash: null },
  commits: [],
}

const shellConfig = {
  enabled: false,
  restrictToAllowedDirectories: true,
  allowedDirectories: [],
  blockedCommands: [],
  rootGuardrail: true,
  defaultTimeoutSeconds: 60,
  maxOutputBytes: 65536,
  updatedAt: NOW,
}

const approvals = {
  requests: [],
  grants: [],
  settings: { waitSeconds: 60 },
}

const memoryPage = (rows: unknown[]) => ({ items: rows, metadata: { total: rows.length, matching: rows.length } })

/** Sidebar reads beyond the home page. Empty lists are valid answers and show each page's empty state. */
export const PAGE_ROUTES: DemoRoute[] = [
  { pattern: /^\/api\/codebase\/status$/, respond: () => codebaseStatus },
  { pattern: /^\/api\/commit-lease\/active$/, respond: () => commitLease },
  { pattern: /^\/api\/project\/scopes$/, respond: () => projectScopes },
  { pattern: /^\/api\/(global|project)\/memories$/, respond: () => memoryPage([]) },
  { pattern: /^\/api\/skills$/, respond: () => skills },
  { pattern: /^\/api\/skills\/store\/installed$/, respond: () => [] },
  { pattern: /^\/api\/docs$/, respond: () => docs },
  { pattern: /^\/api\/audit\/filters$/, respond: () => ({ actors: ["demo-agent"], actions: ["save"] }) },
  { pattern: /^\/api\/audit\/(changes|access)$/, respond: () => auditPage },
  { pattern: /^\/api\/logs$/, respond: () => logFiles },
  { pattern: /^\/api\/logs\/read$/, respond: () => logRead },
  { pattern: /^\/api\/logs\/config$/, respond: () => ({ format: "text" }) },
  { pattern: /^\/api\/db\/sql-files$/, respond: () => [] },
  { pattern: /^\/api\/db-approvals$/, respond: () => approvals },
  { pattern: /^\/api\/db-approvals\/settings$/, respond: () => ({ waitSeconds: 60 }) },
  { pattern: /^\/api\/shell\/config$/, respond: () => shellConfig },
  { pattern: /^\/api\/shell\/jobs$/, respond: () => [] },
  { pattern: /^\/api\/apiker\/(tree|modules|approvals|auto-allow|scratchpad|scratchpad\/folders|presets)$/, respond: () => [] },
  { pattern: /^\/api\/apiker\/inputs$/, respond: () => ({ inputs: "" }) },
  { pattern: /^\/api\/agent\/provider\/profiles$/, respond: () => providers },
  { pattern: /^\/api\/data-backup\/status$/, respond: () => dataBackupStatus },
  { pattern: /^\/api\/data-backup\/log$/, respond: () => [] },
]
