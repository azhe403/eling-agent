import type { DemoRoute } from "@/lib/demo/demo-router"
import type { DatabaseConnection, HealthInfo, JudgeView, MemoryRow, MemoryStats, AuditEvent, RuntimeRow, ToolRow } from "@/app/dashboard/home/data"
import type { UpdateStatusView } from "@/components/update/use-update-status"
import type { NotificationSnapshot } from "@/components/notifications/notification-types"
import { SAMPLE_WORKSPACE_ROOTS } from "@/lib/demo/fixtures/sample-workspaces"

const NOW = "2026-12-29T09:00:00.000Z"
const EARLIER = "2026-12-28T16:30:00.000Z"

const health: HealthInfo = { status: "Healthy", pid: 4242 }

const identity = { name: "Demo User", email: "" }

const stats: MemoryStats = {
  total: 128,
  byType: { Decision: 34, Lesson: 27, Fact: 41, Note: 26 },
  byStatus: { Active: 118, Archived: 10 },
  byScope: { global: 40, "project-local": 88 },
}

const memories: MemoryRow[] = [
  {
    id: "demo-mem-01",
    type: "Decision",
    status: "Active",
    content: "Sample: the API uses cursor paging for every list endpoint.",
    tags: ["api", "paging"],
    createdAt: EARLIER,
    updatedAt: EARLIER,
    scope: "project-local",
    project: { id: "demo-atlas-api", root: SAMPLE_WORKSPACE_ROOTS[0] },
  },
  {
    id: "demo-mem-02",
    type: "Lesson",
    status: "Active",
    content: "Sample: run the migration check before the web build.",
    tags: ["build"],
    createdAt: EARLIER,
    updatedAt: NOW,
    scope: "global",
    project: null,
  },
]

const activity: AuditEvent[] = [
  {
    timestamp: NOW,
    trail: "change",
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
]

const runtimes: RuntimeRow[] = [
  {
    processId: 4242,
    headScopeRoot: SAMPLE_WORKSPACE_ROOTS[0],
    workspaceRoot: SAMPLE_WORKSPACE_ROOTS[0],
    dataDirectory: "/demo/data/atlas-api",
    codebaseEnabled: true,
    isAlive: true,
    lastHeartbeat: NOW,
    startTime: EARLIER,
    mcpEnabled: true,
    mcpTransport: "stdio",
    memoryBytes: 52_428_800,
    cpuPercent: 0.4,
    isDashboardOwner: true,
    dashboardPort: 4317,
  },
  {
    processId: 4311,
    headScopeRoot: SAMPLE_WORKSPACE_ROOTS[1],
    workspaceRoot: SAMPLE_WORKSPACE_ROOTS[1],
    dataDirectory: "/demo/data/atlas-web",
    codebaseEnabled: true,
    isAlive: false,
    lastHeartbeat: EARLIER,
    startTime: EARLIER,
    mcpEnabled: true,
    mcpTransport: "stdio",
    memoryBytes: null,
    cpuPercent: null,
    isDashboardOwner: false,
    dashboardPort: null,
  },
]

const codebaseStatuses = [
  { workspaceRoot: SAMPLE_WORKSPACE_ROOTS[0], files: 412, chunks: 3180, lastIndexedAt: NOW, dbPath: null, dbSizeBytes: 9_437_184 },
  { workspaceRoot: SAMPLE_WORKSPACE_ROOTS[1], files: 260, chunks: 1904, lastIndexedAt: EARLIER, dbPath: null, dbSizeBytes: 5_242_880 },
  { workspaceRoot: SAMPLE_WORKSPACE_ROOTS[2], files: 37, chunks: 211, lastIndexedAt: EARLIER, dbPath: null, dbSizeBytes: 524_288 },
]

const connections: DatabaseConnection[] = [
  {
    id: "demo-db-main",
    name: "Sample Postgres",
    provider: "postgres",
    environment: "development",
    hasConnectionString: true,
    allowAgentMutations: false,
    requireApprovalForMutations: true,
    createdAt: EARLIER,
    lastConnectedAt: NOW,
  },
  {
    id: "demo-db-cache",
    name: "Sample Redis",
    provider: "redis",
    environment: "development",
    hasConnectionString: true,
    allowAgentMutations: false,
    requireApprovalForMutations: true,
    createdAt: EARLIER,
    lastConnectedAt: null,
  },
]

const tools: ToolRow[] = [
  { name: "memory_search", group: "memory", description: "Search saved memories.", enabled: true, isProtected: false },
  { name: "codebase_search", group: "codebase", description: "Search the codebase index.", enabled: true, isProtected: false },
  { name: "shell", group: "shell", description: "Run a shell command (disabled by default).", enabled: false, isProtected: true },
]

const judge: JudgeView = {
  enabled: false,
  baseUrl: null,
  model: null,
  hasApiKey: false,
  isConfigured: false,
  timeoutSeconds: null,
}

const workspaceTrees = {
  group: "flat",
  rows: SAMPLE_WORKSPACE_ROOTS.map((root, index) => ({
    root,
    name: root.split("/").pop() ?? root,
    alive: index === 0,
    processCount: index === 0 ? 1 : 0,
    repositoryRoot: null,
  })),
  nodes: SAMPLE_WORKSPACE_ROOTS.map((root) => ({
    id: `ws:${root}`,
    label: root.split("/").pop() ?? root,
    path: root,
    root,
    alive: root === SAMPLE_WORKSPACE_ROOTS[0],
    roots: [root],
    isRepository: false,
    isWorktree: false,
    children: [],
  })),
}

const notifications: NotificationSnapshot = {
  unread: 1,
  notifications: [
    {
      id: "demo-note-01",
      kind: "memory",
      level: "info",
      title: "Sample notification",
      message: "This notification is part of the demo data.",
      source: "demo",
      workspace: SAMPLE_WORKSPACE_ROOTS[0],
      link: null,
      targetId: null,
      dedupeKey: null,
      createdAt: NOW,
      readAt: null,
    },
  ],
}

const updateStatus: UpdateStatusView = {
  currentVersion: "0.1.0",
  latestVersion: "0.1.0",
  updateAvailable: false,
  releaseUrl: null,
  releaseNotes: null,
  checkedAt: NOW,
  channel: "stable",
  installedVersion: "0.1.0",
  restartRequired: false,
  installSupported: false,
  lastUpdate: null,
  install: null,
}

/** Reads every page on the home and sidebar shell makes on load. */
export const CORE_ROUTES: DemoRoute[] = [
  { pattern: /^\/api\/health\/?$/, respond: () => health },
  { pattern: /^\/api\/system\/identity$/, respond: () => identity },
  { pattern: /^\/api\/notifications$/, respond: () => notifications },
  { pattern: /^\/api\/update\/status$/, respond: () => updateStatus },
  { pattern: /^\/api\/stats\/memories$/, respond: () => stats },
  { pattern: /^\/api\/aggregated\/memories$/, respond: () => ({ items: memories }) },
  { pattern: /^\/api\/audit\/changes$/, respond: () => ({ items: activity }) },
  { pattern: /^\/api\/coordinator\/runtimes$/, respond: () => runtimes },
  { pattern: /^\/api\/coordinator\/projects\/codebase-statuses$/, respond: () => codebaseStatuses },
  { pattern: /^\/api\/coordinator\/workspaces$/, respond: () => workspaceTrees },
  { pattern: /^\/api\/coordinator\/workspaces\/expanded$/, respond: () => ({ expanded: [], collapsed: [] }) },
  { pattern: /^\/api\/databases\/?$/, respond: () => connections },
  { pattern: /^\/api\/tools\/?$/, respond: () => tools },
  { pattern: /^\/api\/judge\/config$/, respond: () => judge },
]
