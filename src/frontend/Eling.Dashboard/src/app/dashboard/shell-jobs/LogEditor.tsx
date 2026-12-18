"use client"

import { useEffect, useMemo, useRef, useState } from "react"
import type * as Monaco from "monaco-editor"

import { parseAnsiLine } from "./ansi"

type Props = {
  /** Raw log lines, including their ANSI bytes. */
  lines: readonly string[]
  /** Called when the reader is at the bottom, so the card can resume auto scroll. */
  onScroll: (atBottom: boolean) => void
  autoScroll?: boolean
  /** Monaco wraps long lines when on, and scrolls sideways when off. */
  wordWrap?: "on" | "off"
  label?: string
}

/**
 * A read-only Monaco editor for a live log. The model holds clean text; ANSI
 * ranges are painted as decorations. Monaco is imported in an effect because
 * the dashboard ships as a static export and the editor touches the DOM as
 * soon as it is loaded.
 */
export function LogEditor({
  lines,
  onScroll,
  autoScroll = false,
  wordWrap = "on",
  label = "Shell job log",
}: Props) {
  const hostRef = useRef<HTMLDivElement>(null)
  const editorRef = useRef<Monaco.editor.IStandaloneCodeEditor | null>(null)
  const monacoRef = useRef<typeof Monaco | null>(null)
  const decorationsRef = useRef<Monaco.editor.IEditorDecorationsCollection | null>(null)
  const valueRef = useRef("")
  const textRef = useRef("")
  const onScrollRef = useRef(onScroll)
  const autoScrollRef = useRef(autoScroll)
  const lastScrollRef = useRef<{ top: number; height: number } | null>(null)
  const layoutScrollRef = useRef(false)
  const [ready, setReady] = useState(false)

  const parsed = useMemo(() => lines.map(parseAnsiLine), [lines])
  const text = useMemo(() => parsed.map((line) => line.text).join("\n"), [parsed])

  useEffect(() => {
    textRef.current = text
  }, [text])

  useEffect(() => {
    onScrollRef.current = onScroll
  }, [onScroll])

  useEffect(() => {
    autoScrollRef.current = autoScroll
  }, [autoScroll])

  useEffect(() => {
    let disposed = false
    const globals = globalThis as typeof globalThis & { MonacoEnvironment?: { getWorker: () => Worker } }
    globals.MonacoEnvironment = {
      getWorker: () => new Worker(URL.createObjectURL(new Blob([""], { type: "text/javascript" }))),
    }

    void import("monaco-editor").then((module) => {
      if (disposed || !hostRef.current) return
      const monaco = module as unknown as typeof Monaco
      monaco.editor.defineTheme("eling-shell-log", {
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
      const editor = monaco.editor.create(hostRef.current, {
        value: textRef.current,
        language: "plaintext",
        theme: "eling-shell-log",
        readOnly: true,
        domReadOnly: true,
        ariaLabel: label,
        automaticLayout: true,
        minimap: { enabled: false },
        fontSize: 12,
        lineNumbers: "on",
        lineNumbersMinChars: 4,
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
        // A reflow (wrap change, model swap) is not a reader scroll: it must
        // never move the auto scroll choice.
        if (layoutScrollRef.current) return
        const top = editor.getScrollTop()
        const height = editor.getScrollHeight()
        const last = lastScrollRef.current
        lastScrollRef.current = { top, height }
        // Second guard for a reflow event that arrives after the suppression
        // window: the height moved while the top stayed.
        if (last && height !== last.height && top === last.top) return
        const view = editor.getLayoutInfo().height
        onScrollRef.current(top + view >= height - 24)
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

  useEffect(() => {
    if (!ready) return
    const monaco = monacoRef.current
    const decorations = decorationsRef.current
    if (!monaco || !decorations) return

    decorations.set(parsed.flatMap((line, index) =>
      line.spans.map((span) => ({
        range: new monaco.Range(index + 1, span.start + 1, index + 1, span.end + 1),
        options: { inlineClassName: span.className },
      })),
    ))
  }, [parsed, ready])

  useEffect(() => {
    const editor = editorRef.current
    if (!editor) return

    // Wrapping reflows the content: scrollHeight moves and Monaco may clamp
    // scrollTop, so the bottom check would read false and switch auto scroll
    // off although the reader never scrolled. Suppress the events of this
    // layout change and, only when already following, go back to the newest
    // line - an off auto scroll must stay off.
    layoutScrollRef.current = true
    editor.updateOptions({ wordWrap })
    if (autoScrollRef.current) {
      const model = editor.getModel()
      if (model) editor.revealLine(model.getLineCount())
    }

    const timer = window.setTimeout(() => {
      layoutScrollRef.current = false
      // The reflow has settled: compare later events against this layout, not
      // the one from before the toggle.
      lastScrollRef.current = { top: editor.getScrollTop(), height: editor.getScrollHeight() }
    }, 0)
    return () => window.clearTimeout(timer)
  }, [ready, wordWrap])

  useEffect(() => {
    if (!ready || !autoScroll) return
    const editor = editorRef.current
    const model = editor?.getModel()
    if (editor && model) editor.revealLine(model.getLineCount())
  }, [autoScroll, lines.length, ready])

  return (
    <div
      ref={hostRef}
      data-testid="log-editor"
      data-lines={lines.length}
      data-wrap={wordWrap}
      className="shell-jobs-log h-full min-h-0 w-full overflow-hidden"
    />
  )
}
