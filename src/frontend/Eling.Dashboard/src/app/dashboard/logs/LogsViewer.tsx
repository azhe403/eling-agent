"use client"

import { useEffect, useMemo, useRef, useState } from "react"
import type * as Monaco from "monaco-editor"
import { useTheme } from "next-themes"

const DARK_THEME = "eling-logs-dark"
const LIGHT_THEME = "eling-logs-light"

type Props = {
  /** Log lines, already merged (history + live). */
  lines: readonly string[]
  /** Called when the reader is at the bottom, so the page can resume auto scroll. */
  onScroll: (atBottom: boolean) => void
  autoScroll?: boolean
  /** Monaco wraps long lines when on, and scrolls sideways when off. */
  wordWrap?: "on" | "off"
  label?: string
}

/**
 * Short level name for one raw log line. JSONL lines are objects, so they get
 * their own branch: Serilog's core JsonFormatter writes plain "Level" fields
 * with the full name, not the OTel-compact "@lt" form. Text lines carry the
 * bracketed Serilog token.
 */
function levelOf(line: string): string {
  if (line.trimStart().startsWith("{")) {
    const jm = line.match(/"Level":"(Verbose|Debug|Information|Warning|Error|Fatal)"/i)
    if (!jm) return "info"
    const t = jm[1].toLowerCase()
    if (t === "error" || t === "fatal") return "error"
    if (t === "warning") return "warn"
    if (t === "debug" || t === "verbose") return "debug"
    return "info"
  }
  const m = line.match(/\[(DBG|INF|WRN|ERR|FTL|DEBUG|INFO|WARN|ERROR|FATAL)\]/i)
  if (!m) return "info"
  const t = m[1].toUpperCase()
  if (t.startsWith("ERR") || t === "FTL" || t === "FATAL") return "error"
  if (t === "WRN" || t === "WARN") return "warn"
  if (t === "DBG" || t === "DEBUG") return "debug"
  return "info"
}

/** Decoration class per level; info keeps the theme's own foreground. */
const levelClass: Record<string, string> = {
  error: "log-line-error",
  warn: "log-line-warn",
  debug: "log-line-debug",
  info: "",
}

/**
 * A read-only Monaco editor for the backend log. The model holds the lines;
 * level colours are painted as decorations. Monaco is imported in an effect
 * because the dashboard ships as a static export and the editor touches the
 * DOM as soon as it is loaded.
 */
export function LogsViewer({
  lines,
  onScroll,
  autoScroll = false,
  wordWrap = "off",
  label = "Backend log",
}: Props) {
  const hostRef = useRef<HTMLDivElement>(null)
  const editorRef = useRef<Monaco.editor.IStandaloneCodeEditor | null>(null)
  const monacoRef = useRef<typeof Monaco | null>(null)
  const decorationsRef = useRef<Monaco.editor.IEditorDecorationsCollection | null>(null)
  const valueRef = useRef("")
  const textRef = useRef("")
  const onScrollRef = useRef(onScroll)
  const themeRef = useRef(DARK_THEME)
  const [ready, setReady] = useState(false)
  const { resolvedTheme } = useTheme()

  const text = useMemo(() => lines.join("\n"), [lines])
  const levelNames = useMemo(() => lines.map(levelOf), [lines])

  useEffect(() => {
    textRef.current = text
  }, [text])

  useEffect(() => {
    onScrollRef.current = onScroll
  }, [onScroll])

  // The theme name the editor is created with; later switches go through
  // setTheme below. next-themes resolves "system" to light or dark here.
  useEffect(() => {
    themeRef.current = resolvedTheme === "dark" ? DARK_THEME : LIGHT_THEME
  }, [resolvedTheme])

  useEffect(() => {
    let disposed = false
    const globals = globalThis as typeof globalThis & { MonacoEnvironment?: { getWorker: () => Worker } }
    globals.MonacoEnvironment = {
      getWorker: () => new Worker(URL.createObjectURL(new Blob([""], { type: "text/javascript" }))),
    }

    void import("monaco-editor").then((module) => {
      if (disposed || !hostRef.current) return
      const monaco = module as unknown as typeof Monaco
      monaco.editor.defineTheme(DARK_THEME, {
        base: "vs-dark",
        inherit: true,
        rules: [],
        colors: {
          "editor.background": "#0b1120",
          "editor.foreground": "#e2e8f0",
          "editorLineNumber.foreground": "#64748b",
          "editorLineNumber.activeForeground": "#cbd5e1",
          "editor.selectionBackground": "#33415580",
          "editor.lineHighlightBackground": "#0b1120",
          "editorCursor.foreground": "#94a3b8",
        },
      })
      monaco.editor.defineTheme(LIGHT_THEME, {
        base: "vs",
        inherit: true,
        rules: [],
        colors: {
          "editor.background": "#ffffff",
          "editor.foreground": "#0f172a",
          "editorLineNumber.foreground": "#94a3b8",
          "editorLineNumber.activeForeground": "#334155",
          "editor.selectionBackground": "#cbd5e180",
          "editor.lineHighlightBackground": "#ffffff",
          "editorCursor.foreground": "#475569",
        },
      })
      const editor = monaco.editor.create(hostRef.current, {
        value: textRef.current,
        language: "plaintext",
        theme: themeRef.current,
        readOnly: true,
        domReadOnly: true,
        ariaLabel: label,
        automaticLayout: true,
        minimap: { enabled: false },
        fontSize: 12,
        lineNumbers: "on",
        lineNumbersMinChars: 5,
        glyphMargin: false,
        folding: false,
        contextmenu: false,
        scrollBeyondLastLine: false,
        wordWrap,
        renderLineHighlight: "none",
        overviewRulerLanes: 0,
        padding: { top: 8, bottom: 8 },
      })
      editorRef.current = editor
      monacoRef.current = monaco
      decorationsRef.current = editor.createDecorationsCollection()
      valueRef.current = textRef.current
      editor.onDidScrollChange(() => {
        const view = editor.getLayoutInfo().height
        const atBottom = editor.getScrollTop() + view >= editor.getScrollHeight() - 24
        onScrollRef.current(atBottom)
      })
      setReady(true)
    })

    return () => {
      disposed = true
      decorationsRef.current = null
      editorRef.current?.dispose()
      editorRef.current = null
      monacoRef.current = null
      setReady(false)
    }
    // The editor is created once; later changes flow through refs and effects.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  // The editor is read-only through the UI, so programmatic edits are the only
  // way to feed it. Replace the model and put the viewport back where it was;
  // the reveal effect moves it to the newest line when auto scroll is on.
  useEffect(() => {
    if (!ready) return
    const editor = editorRef.current
    if (!editor || text === valueRef.current) return

    const scrollTop = editor.getScrollTop()
    editor.setValue(text)
    editor.setScrollTop(scrollTop)
    valueRef.current = text
  }, [ready, text])

  // One decoration per coloured line, spanning its text. Monaco paints token
  // colours itself, so the level classes win with !important in globals.css.
  useEffect(() => {
    if (!ready) return
    const monaco = monacoRef.current
    const decorations = decorationsRef.current
    if (!monaco || !decorations) return

    decorations.set(
      levelNames.flatMap((level, index) => {
        const className = levelClass[level]
        const length = lines[index]?.length ?? 0
        if (!className || length === 0) return []
        return [{
          range: new monaco.Range(index + 1, 1, index + 1, length + 1),
          options: { inlineClassName: className },
        }]
      }),
    )
  }, [levelNames, lines, ready])

  useEffect(() => {
    const editor = editorRef.current
    if (editor) editor.updateOptions({ wordWrap })
  }, [ready, wordWrap])

  // Follow the dashboard's light/dark switch without rebuilding the editor.
  useEffect(() => {
    const monaco = monacoRef.current
    if (!ready || !monaco) return
    monaco.editor.setTheme(resolvedTheme === "dark" ? DARK_THEME : LIGHT_THEME)
  }, [ready, resolvedTheme])

  useEffect(() => {
    if (!ready || !autoScroll) return
    const editor = editorRef.current
    const model = editor?.getModel()
    if (editor && model) editor.revealLine(model.getLineCount())
  }, [autoScroll, lines.length, ready])

  return (
    <div
      ref={hostRef}
      data-testid="logs-viewer"
      data-lines={lines.length}
      data-wrap={wordWrap}
      className="logs-viewer h-full min-h-0 w-full overflow-hidden"
    />
  )
}
