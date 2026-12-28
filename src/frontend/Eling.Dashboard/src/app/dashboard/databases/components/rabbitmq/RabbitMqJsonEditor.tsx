"use client"

import { useEffect, useRef } from "react"
import type * as Monaco from "monaco-editor"

export interface RabbitMqJsonEditorProps {
  value: string
  onChange: (value: string) => void
  /** The resolved app theme; the editor follows it. */
  dark: boolean
}

/**
 * The JSON message editor of the publish form. Monaco is imported in an effect,
 * never at module scope: the dashboard is a static export and Monaco touches the
 * DOM as soon as it loads. Same setup as the SQL editor, without its completion.
 */
export function RabbitMqJsonEditor({ value, onChange, dark }: RabbitMqJsonEditorProps) {
  const hostRef = useRef<HTMLDivElement>(null)
  const editorRef = useRef<Monaco.editor.IStandaloneCodeEditor | null>(null)
  const monacoRef = useRef<typeof Monaco | null>(null)
  const onChangeRef = useRef(onChange)
  const valueRef = useRef(value)

  useEffect(() => {
    onChangeRef.current = onChange
    valueRef.current = value
  }, [onChange, value])

  useEffect(() => {
    let disposed = false

    // Main-thread features only: a quiet no-op worker avoids the static export's worker-URL error.
    const globals = globalThis as typeof globalThis & {
      MonacoEnvironment?: { getWorker: () => Worker }
    }
    globals.MonacoEnvironment = {
      getWorker: () => new Worker(URL.createObjectURL(new Blob([""], { type: "text/javascript" }))),
    }

    void import("monaco-editor").then((module) => {
      if (disposed || !hostRef.current) return
      const monaco = module as unknown as typeof Monaco
      monacoRef.current = monaco
      const editor = monaco.editor.create(hostRef.current, {
        value: valueRef.current,
        language: "json",
        theme: dark ? "vs-dark" : "vs",
        automaticLayout: true,
        minimap: { enabled: false },
        fontSize: 13,
        lineNumbers: "on",
        scrollBeyondLastLine: false,
        wordWrap: "on",
      })
      editorRef.current = editor
      editor.onDidChangeModelContent(() => onChangeRef.current(editor.getValue()))
    })

    return () => {
      disposed = true
      editorRef.current?.dispose()
      editorRef.current = null
      monacoRef.current = null
    }
    // The editor is created once; the theme and value are applied by the effects below.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  useEffect(() => {
    monacoRef.current?.editor.setTheme(dark ? "vs-dark" : "vs")
  }, [dark])

  useEffect(() => {
    const editor = editorRef.current
    if (editor && editor.getValue() !== value) editor.setValue(value)
  }, [value])

  return <div ref={hostRef} aria-label="Message body" className="h-40 w-full rounded border" />
}
