"use client"

import { useEffect, useRef } from "react"
import type * as Monaco from "monaco-editor"
import { registerSqlCompletion, type CompletionContext } from "./completion"

export interface MonacoSqlEditorProps {
  value: string
  onChange: (value: string) => void
  onRun: () => void
  getContext: () => CompletionContext
}

/**
 * Monaco is imported in an effect, never at module scope: the dashboard is a
 * static export and Monaco touches the DOM as soon as it is loaded.
 */
export function MonacoSqlEditor({ value, onChange, onRun, getContext }: MonacoSqlEditorProps) {
  const hostRef = useRef<HTMLDivElement>(null)
  const editorRef = useRef<Monaco.editor.IStandaloneCodeEditor | null>(null)
  const valueRef = useRef(value)
  const onChangeRef = useRef(onChange)
  const onRunRef = useRef(onRun)
  const getContextRef = useRef(getContext)

  useEffect(() => {
    valueRef.current = value
    onChangeRef.current = onChange
    onRunRef.current = onRun
    getContextRef.current = getContext
  }, [value, onChange, onRun, getContext])

  useEffect(() => {
    let disposed = false
    let completion: Monaco.IDisposable | null = null

    // Next's static export rewrites monaco's `import.meta.url` worker URL into a
    // path with a fragment that a blob worker cannot resolve. This app only
    // uses main-thread features (Monarch highlighting + our own completion
    // provider), so a quiet no-op worker avoids the console error chain.
    const globals = globalThis as typeof globalThis & {
      MonacoEnvironment?: { getWorker: () => Worker }
    }
    globals.MonacoEnvironment = {
      getWorker: () => new Worker(URL.createObjectURL(new Blob([""], { type: "text/javascript" }))),
    }

    void import("monaco-editor").then((module) => {
      if (disposed || !hostRef.current) return
      const monaco = module as unknown as typeof Monaco
      const editor = monaco.editor.create(hostRef.current, {
        value: valueRef.current,
        language: "sql",
        theme: "vs-dark",
        automaticLayout: true,
        minimap: { enabled: false },
        fontSize: 13,
        lineNumbers: "on",
        scrollBeyondLastLine: false,
        wordWrap: "on",
        tabCompletion: "on",
        acceptSuggestionOnEnter: "on",
        suggestOnTriggerCharacters: true,
      })
      editorRef.current = editor
      editor.onDidChangeModelContent(() => onChangeRef.current(editor.getValue()))
      editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter, () => onRunRef.current())
      completion = registerSqlCompletion(monaco, () => getContextRef.current())
    })

    return () => {
      disposed = true
      completion?.dispose()
      editorRef.current?.dispose()
      editorRef.current = null
    }
  }, [])

  useEffect(() => {
    const editor = editorRef.current
    if (editor && editor.getValue() !== value) editor.setValue(value)
  }, [value])

  return <div ref={hostRef} className="h-full min-h-40 w-full" />
}
