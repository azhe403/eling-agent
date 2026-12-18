export const METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"] as const

const METHOD_COLORS: Record<string, string> = {
  GET: "text-emerald-600 dark:text-emerald-400",
  POST: "text-amber-600 dark:text-amber-400",
  PUT: "text-sky-600 dark:text-sky-400",
  PATCH: "text-violet-600 dark:text-violet-400",
  DELETE: "text-red-600 dark:text-red-400",
}

/** The method's colour, shared by the label, the tree and the dropdown. */
export function methodColor(method: string): string {
  return METHOD_COLORS[method] ?? "text-muted-foreground"
}

// The badge's tinted surface, one tone per method; HEAD and OPTIONS stay muted.
const METHOD_BADGES: Record<string, string> = {
  GET: "border-emerald-500/40 bg-emerald-500/10 text-emerald-600 dark:text-emerald-400",
  POST: "border-amber-500/40 bg-amber-500/10 text-amber-600 dark:text-amber-400",
  PUT: "border-sky-500/40 bg-sky-500/10 text-sky-600 dark:text-sky-400",
  PATCH: "border-violet-500/40 bg-violet-500/10 text-violet-600 dark:text-violet-400",
  DELETE: "border-red-500/40 bg-red-500/10 text-red-600 dark:text-red-400",
}

/**
 * The method as its own badge, so a request name never has to carry it: the
 * tree, the tab strip and the request panel all show this beside the name.
 */
export function MethodBadge({ method, className }: { method?: string | null; className?: string }) {
  if (!method) return null
  return (
    <span
      className={`shrink-0 rounded border px-1 text-[10px] font-semibold leading-4 ${
        METHOD_BADGES[method] ?? "border-border bg-muted text-muted-foreground"} ${className ?? ""}`}
    >
      {method}
    </span>
  )
}

export function MethodName({ method }: { method: string }) {
  return (
    <span className={`shrink-0 text-[0.65rem] font-semibold ${methodColor(method)}`}>
      {method}
    </span>
  )
}

/**
 * Shows a request's method badge and its name. A path name is cut before its
 * last segment so that segment stays readable in a narrow tab.
 */
export function MethodLabel({ method, name }: { method?: string | null; name: string }) {
  const cut = name.startsWith("/") ? name.lastIndexOf("/") : -1
  const head = cut > 0 ? name.slice(0, cut) : ""
  const tail = cut > 0 ? name.slice(cut) : name

  return (
    <span className="flex min-w-0 items-center gap-1.5">
      <MethodBadge method={method} />
      <span className="flex min-w-0">
        <span className="truncate">{head}</span>
        <span className="max-w-44 shrink-0 truncate">{tail}</span>
      </span>
    </span>
  )
}
