"use client"

import { useEffect, useRef } from "react"
import type * as Monaco from "monaco-editor"

type Props = {
  value: string
  /** Absent makes the editor read-only. */
  onChange?: (value: string) => void
  onSubmit?: () => void
  language?: "json" | "plaintext"
  /** Gives the editor a name for assistive technology. */
  label: string
  /** A number for a fixed height, or 100% to fill a flex parent. */
  height: number | string
  /**
   * Wraps long lines instead of scrolling sideways. Monaco keeps the line
   * numbers aligned on wrapped lines, so there is no separate gutter to fix.
   * Defaults to on.
   */
  wrap?: boolean
}

/**
 * Monaco is imported in an effect, never at module scope: the dashboard is a
 * static export and Monaco touches the DOM as soon as it is loaded. Only
 * main-thread features are used (highlighting, folding, find), so the worker
 * is a quiet no-op, as in the SQL editor.
 */
export function CodeEditor({ value, onChange, onSubmit, language = "json", label, height, wrap = true }: Props) {
  const hostRef = useRef<HTMLDivElement>(null)
  const editorRef = useRef<Monaco.editor.IStandaloneCodeEditor | null>(null)
  const valueRef = useRef(value)
  const onChangeRef = useRef(onChange)
  const onSubmitRef = useRef(onSubmit)
  const readOnly = onChange === undefined

  useEffect(() => {
    valueRef.current = value
    onChangeRef.current = onChange
    onSubmitRef.current = onSubmit
  }, [value, onChange, onSubmit])

  useEffect(() => {
    let disposed = false
    const globals = globalThis as typeof globalThis & { MonacoEnvironment?: { getWorker: () => Worker } }
    globals.MonacoEnvironment = {
      getWorker: () => new Worker(URL.createObjectURL(new Blob([""], { type: "text/javascript" }))),
    }

    void import("monaco-editor").then((module) => {
      if (disposed || !hostRef.current) return
      const monaco = module as unknown as typeof Monaco
      const editor = monaco.editor.create(hostRef.current, {
        value: valueRef.current,
        language,
        theme: "vs-dark",
        readOnly,
        ariaLabel: label,
        automaticLayout: true,
        minimap: { enabled: false },
        fontSize: 12,
        lineNumbers: "on",
        scrollBeyondLastLine: false,
        wordWrap: wrap ? "on" : "off",
        // No sideways scrollbar while wrapped; the lines wrap instead.
        scrollbar: { horizontal: wrap ? "hidden" : "auto" },
        folding: true,
        renderLineHighlight: readOnly ? "none" : "line",
        overviewRulerLanes: 0,
        padding: { top: 8, bottom: 8 },
      })
      editorRef.current = editor
      editor.onDidChangeModelContent(() => onChangeRef.current?.(editor.getValue()))
      editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter, () => onSubmitRef.current?.())
    })

    return () => {
      disposed = true
      editorRef.current?.dispose()
      editorRef.current = null
    }
    // The editor is created once; later changes flow through the refs and effects below.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  useEffect(() => {
    const editor = editorRef.current
    if (editor && editor.getValue() !== value) editor.setValue(value)
  }, [value])

  // Toggling Wrap re-lays the same document; nothing is reloaded.
  useEffect(() => {
    editorRef.current?.updateOptions({
      wordWrap: wrap ? "on" : "off",
      scrollbar: { horizontal: wrap ? "hidden" : "auto" },
    })
  }, [wrap])

  return <div ref={hostRef} style={{ height }} className="w-full overflow-hidden rounded-lg border" />
}
