/**
 * Health read from a job's own log, not from its process status: a dotnet
 * watch server can stay Running while its log says the build failed. The tail
 * is the truth, so the answer is derived on every render and disappears by
 * itself when the log recovers or the job is restarted.
 */

export type LogHealthKind = "build-error" | "exception" | "crash"

export type LogHealth = {
  kind: LogHealthKind
  /** Short badge text, e.g. "log: build error". */
  label: string
  /** The offending line, trimmed and capped, for the tooltip. */
  summary: string
}

type FailurePattern = { kind: LogHealthKind; label: string; pattern: RegExp }

const FAILURE_PATTERNS: FailurePattern[] = [
  {
    kind: "build-error",
    label: "log: build error",
    pattern: /dotnet watch.*(fix the error|press ctrl\+c)/i,
  },
  { kind: "build-error", label: "log: build error", pattern: /\berror CS\d{4}\b/i },
  { kind: "build-error", label: "log: build error", pattern: /\b\d+ Error\(s\)\b/i },
  { kind: "exception", label: "log: exception", pattern: /unhandled exception/i },
  {
    kind: "crash",
    label: "log: crashed",
    pattern: /(segmentation fault|stack overflow|fatal error|panic:|process (crashed|terminated))/i,
  },
]

/**
 * Lines that prove the failure was fixed. Deliberately narrow: "watching for
 * file changes" also appears while a broken build waits, so it is not proof.
 */
const RECOVERED =
  /(build succeeded|compiled successfully|ready in \d|application started|now listening on)/i

const SUMMARY_LIMIT = 160

/** The last failure in the tail, or null when there is none or it was fixed. */
export function detectLogHealth(lines: readonly string[]): LogHealth | null {
  const matches: Array<{ pattern: number; index: number }> = []
  lines.forEach((line, index) => {
    FAILURE_PATTERNS.forEach((candidate, pattern) => {
      if (candidate.pattern.test(line)) {
        matches.push({ pattern, index })
      }
    })
  })

  const last = matches.at(-1)
  if (!last) {
    return null
  }

  if (lines.slice(last.index + 1).some((line) => RECOVERED.test(line))) {
    return null
  }

  const hit = FAILURE_PATTERNS[last.pattern]
  const summary = lines[last.index].trim()
  return {
    kind: hit.kind,
    label: hit.label,
    summary: summary.length > SUMMARY_LIMIT ? summary.slice(0, SUMMARY_LIMIT - 1) + "…" : summary,
  }
}
