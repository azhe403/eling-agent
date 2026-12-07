/**
 * A command that thinks it is writing to a terminal wraps its output in escape
 * sequences for colour and cursor movement. A web page cannot interpret them,
 * so the viewer shows the words and, where it can, paints the ranges the codes
 * named. The log file and the log API stay byte-for-byte as the shell wrote them.
 */

const ESC = String.fromCharCode(27)
const BEL = String.fromCharCode(7)

// CSI: colours, cursor moves and erase. OSC: window titles and hyperlinks.
// The last alternative covers two-byte escapes such as ESC \.
const ANSI = new RegExp(
  `${ESC}\\[[0-?]*[ -/]*[@-~]|${ESC}\\][^${BEL}${ESC}]*(?:${BEL}|${ESC}\\\\)|${ESC}[@-Z\\\\-_]`,
  "g",
)

export type AnsiSpan = {
  readonly start: number
  readonly end: number
  readonly className: string
}

export type AnsiLine = {
  /** The line with all escape sequences removed. */
  readonly text: string
  /** Ranges in `text` that carry a colour or a font style. */
  readonly spans: readonly AnsiSpan[]
}

type Style = {
  fg?: number
  bold: boolean
  dim: boolean
}

const INITIAL: Style = { bold: false, dim: false }

function styleClass(style: Style): string {
  const classes: string[] = []
  if (style.fg !== undefined) classes.push(`ansi-fg-${style.fg}`)
  if (style.bold) classes.push("ansi-bold")
  if (style.dim) classes.push("ansi-dim")
  return classes.join(" ")
}

function applySgr(style: Style, parameters: readonly number[]): Style {
  const next = { ...style }
  for (let i = 0; i < parameters.length; i++) {
    const code = parameters[i] ?? 0
    if (code === 0) {
      Object.assign(next, INITIAL)
    } else if (code === 1) {
      next.bold = true
    } else if (code === 2) {
      next.dim = true
    } else if (code === 22) {
      next.bold = false
      next.dim = false
    } else if (code === 39) {
      next.fg = undefined
    } else if ((code >= 30 && code <= 37) || (code >= 90 && code <= 97)) {
      next.fg = code
    } else if (code === 38 || code === 48) {
      // 256-colour and RGB settings need generated CSS classes. Skip the
      // operands; the following text stays plain and readable.
      const mode = parameters[i + 1]
      i += mode === 5 ? 2 : mode === 2 ? 5 : 0
    }
  }
  return next
}

/** Split one raw log line into clean text plus the ranges to colour. */
export function parseAnsiLine(raw: string): AnsiLine {
  if (!raw.includes(ESC)) return { text: raw, spans: [] }

  let text = ""
  let style: Style = { ...INITIAL }
  const spans: AnsiSpan[] = []
  let last = 0

  for (const match of raw.matchAll(ANSI)) {
    const index = match.index ?? 0
    const chunk = raw.slice(last, index)
    if (chunk.length > 0) {
      const className = styleClass(style)
      if (className) spans.push({ start: text.length, end: text.length + chunk.length, className })
      text += chunk
    }

    const sequence = match[0]
    if (sequence.startsWith(`${ESC}[`) && sequence.endsWith("m")) {
      const body = sequence.slice(2, -1)
      style = applySgr(style, body.split(";").map((part) => (part === "" ? 0 : Number(part))))
    }
    last = index + sequence.length
  }

  const tail = raw.slice(last)
  if (tail.length > 0) {
    const className = styleClass(style)
    if (className) spans.push({ start: text.length, end: text.length + tail.length, className })
    text += tail
  }

  return { text, spans }
}

/** Escape-free copy for search, copy and any surface that cannot paint ranges. */
export function stripAnsi(text: string): string {
  return text.includes(ESC) ? text.replace(ANSI, "") : text
}
