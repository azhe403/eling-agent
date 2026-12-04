/**
 * The order the Shell Jobs list is drawn in, following docs/sorting-standard.md:
 * the server arranges the rows (`GET /api/shell/jobs?sort=&order=`), so nothing
 * here touches them. This module only names the keys, labels them, and builds
 * the query. The pair itself lives in `usePersistedState` (URL, then storage,
 * then default), the same way the Docs and Databases pages keep theirs.
 */

export const JOB_SORT_KEYS = ["name", "workspace", "status", "started"] as const

export type JobSortKey = (typeof JOB_SORT_KEYS)[number]

export const JOB_ORDERS = ["asc", "desc"] as const

export type JobSortOrder = (typeof JOB_ORDERS)[number]

export const DEFAULT_JOB_SORT: JobSortKey = "name"

export const DEFAULT_JOB_ORDER: JobSortOrder = "asc"

/** "Ascending" is a column's natural order: A to Z, running first, newest first. */
export const JOB_SORT_COPY: Record<JobSortKey, { label: string; title: string }> = {
  name: { label: "Name", title: "The command line, A to Z" },
  workspace: { label: "Workspace", title: "The folder the job ran in, A to Z" },
  status: { label: "Status", title: "Running first, then Exited, Stopped and Lost" },
  started: { label: "Started", title: "When the job started, newest first" },
}

/** The query string the fetch asks for; empty for the default pair so the request stays clean. */
export const jobSortQuery = (sort: JobSortKey, order: JobSortOrder): string =>
  sort === DEFAULT_JOB_SORT && order === DEFAULT_JOB_ORDER ? "" : `?sort=${sort}&order=${order}`

/** The folder a job ran in: the last segment of its working directory. Display only; the server sorts with its own copy. */
export function workspaceName(workingDirectory: string): string {
  const name = workingDirectory.split(/[\\/]/).filter(Boolean).at(-1) ?? ""
  return name === "." || name === ".." ? "" : name
}
