"use client"

import { useEffect, useRef } from "react"
import type * as Monaco from "monaco-editor"
import { useTheme } from "next-themes"

const DARK_THEME = "eling-curl-dark"
const LIGHT_THEME = "eling-curl-light"

type Props = {
  value: string
  onChange: (value: string) => void
  label?: string
}

/**
 * A small editable Monaco box for a curl command - the project's multiline
 * standard. Shell highlighting, wrapped lines, no minimap, a few rows tall.
 * Monaco is imported in an effect because the dashboard ships as a static
 * export and the editor touches the DOM as soon as it is loaded.
 */
export function CurlCommandEditor({ value, onChange, label = "curl command" }: Props) {
  const hostRef = useRef<HTMLDivElement>(null)
  const editorRef = useRef<Monaco.editor.IStandaloneCodeEditor | null>(null)
  const onChangeRef = useRef(onChange)
  const valueRef = useRef(value)
  const themeRef = useRef(DARK_THEME)
  const { resolvedTheme } = useTheme()

  useEffect(() => { onChangeRef.current = onChange }, [onChange])
  useEffect(() => { valueRef.current = value }, [value])
  useEffect(() => { themeRef.current = resolvedTheme === "dark" ? DARK_THEME : LIGHT_THEME }, [resolvedTheme])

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
          "editor.selectionBackground": "#33415580",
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
          "editor.selectionBackground": "#cbd5e180",
          "editorCursor.foreground": "#475569",
        },
      })
      const editor = monaco.editor.create(hostRef.current, {
        value: valueRef.current,
        language: "shell",
        theme: themeRef.current,
        ariaLabel: label,
        automaticLayout: true,
        minimap: { enabled: false },
        fontSize: 12,
        lineNumbers: "off",
        glyphMargin: false,
        folding: false,
        scrollBeyondLastLine: false,
        wordWrap: "on",
        overviewRulerLanes: 0,
        renderLineHighlight: "none",
        padding: { top: 6, bottom: 6 },
        scrollbar: { vertical: "auto", horizontal: "hidden" },
      })
      editor.onDidChangeModelContent(() => onChangeRef.current(editor.getValue()))
      editorRef.current = editor
    })

    return () => {
      disposed = true
      editorRef.current?.dispose()
      editorRef.current = null
    }
    // Created once; later changes flow through refs and the value effect.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  // An external change (dialog reset) replaces the model without looping on typing.
  useEffect(() => {
    const editor = editorRef.current
    if (editor && value !== editor.getValue()) editor.setValue(value)
  }, [value])

  return <div ref={hostRef} className="h-24 w-full overflow-hidden rounded-lg border" />
}
