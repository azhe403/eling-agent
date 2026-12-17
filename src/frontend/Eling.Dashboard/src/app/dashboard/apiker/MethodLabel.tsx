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

export function MethodName({ method }: { method: string }) {
  return (
    <span className={`shrink-0 text-[0.65rem] font-semibold ${methodColor(method)}`}>
      {method}
    </span>
  )
}

/**
 * Shows a request name. A "METHOD /path" name gets a coloured method, and the
 * path is cut before its last segment so that segment stays readable.
 */
export function MethodLabel({ name }: { name: string }) {
  const [, method, path] = /^(GET|POST|PUT|PATCH|DELETE|HEAD|OPTIONS)\s+(.+)$/.exec(name) ?? []
  if (!method || !path) return <span className="truncate">{name}</span>

  const cut = path.lastIndexOf("/")
  const head = cut > 0 ? path.slice(0, cut) : ""
  const tail = cut > 0 ? path.slice(cut) : path

  return (
    <span className="flex min-w-0 items-baseline gap-1.5">
      <MethodName method={method} />
      <span className="flex min-w-0">
        <span className="truncate">{head}</span>
        <span className="max-w-44 shrink-0 truncate">{tail}</span>
      </span>
    </span>
  )
}
