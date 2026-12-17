"use client"

import { useEffect, useRef, useState, type RefObject } from "react"
import type * as Monaco from "monaco-editor"

/** The viewport numbers a log reader needs to tell "at the bottom" from a scroll. */
export type MonacoScrollPosition = {
  scrollTop: number
  scrollHeight: number
  /** The visible height of the editor, not of the whole document. */
  clientHeight: number
}

export type MonacoEditorCallbacks = {
  /**
   * Runs with the loaded Monaco before the editor exists - for registering a
   * theme the create options already name.
   */
  beforeCreate?: (monaco: typeof Monaco) => void
  /** Runs once, right after the editor is created. */
  onMount?: (editor: Monaco.editor.IStandaloneCodeEditor, monaco: typeof Monaco) => void
  onScrollChange?: (position: MonacoScrollPosition) => void
  onValueChange?: (value: string) => void
}

export type MonacoEditorOptions = Monaco.editor.IStandaloneEditorConstructionOptions

export type MonacoEditorHandle = {
  /** Attach to the div the editor is created in. */
  hostRef: RefObject<HTMLDivElement | null>
  editorRef: RefObject<Monaco.editor.IStandaloneCodeEditor | null>
  monacoRef: RefObject<typeof Monaco | null>
  /** True once the editor exists; effects that decorate or reveal wait for it. */
  ready: boolean
}

// Options that only exist at creation: they describe the model, not the editor,
// so they are not sent through updateOptions.
const CONSTRUCTION_ONLY = new Set(["value", "model", "language", "theme"])

/**
 * The dashboard's one Monaco integration: loads Monaco in an effect (the
 * dashboard is a static export, so it must not touch the DOM at module load),
 * creates one editor in the host div, disposes it on unmount, applies changed
 * options, and keeps the value in sync without losing the reader's scroll
 * position. Callers own what the editor means: decoration collections, log
 * auto scroll, keyboard commands - through the returned refs and callbacks.
 */
export function useMonacoEditor(
  options: MonacoEditorOptions,
  callbacks: MonacoEditorCallbacks = {},
): MonacoEditorHandle {
  const hostRef = useRef<HTMLDivElement>(null)
  const editorRef = useRef<Monaco.editor.IStandaloneCodeEditor | null>(null)
  const monacoRef = useRef<typeof Monaco | null>(null)
  const [ready, setReady] = useState(false)

  // The latest props, read by the once-created editor and its listeners.
  const optionsRef = useRef(options)
  const callbacksRef = useRef(callbacks)
  // What the editor was last configured with, so an update sends only the
  // options that actually changed.
  const appliedRef = useRef<Record<string, unknown>>({})

  // Refs are synced in an effect, never written during render.
  useEffect(() => {
    optionsRef.current = options
    callbacksRef.current = callbacks
  })

  useEffect(() => {
    let disposed = false
    const globals = globalThis as typeof globalThis & { MonacoEnvironment?: { getWorker: () => Worker } }
    globals.MonacoEnvironment ??= {
      getWorker: () => new Worker(URL.createObjectURL(new Blob([""], { type: "text/javascript" }))),
    }

    void import("monaco-editor").then((module) => {
      if (disposed || !hostRef.current) return
      const monaco = module as unknown as typeof Monaco
      monacoRef.current = monaco
      callbacksRef.current.beforeCreate?.(monaco)

      const editor = monaco.editor.create(hostRef.current, optionsRef.current)
      editorRef.current = editor
      appliedRef.current = optionsRef.current as Record<string, unknown>
      setReady(true)
      callbacksRef.current.onMount?.(editor, monaco)

      editor.onDidChangeModelContent(() => callbacksRef.current.onValueChange?.(editor.getValue()))
      if (callbacksRef.current.onScrollChange) {
        editor.onDidScrollChange((event) => callbacksRef.current.onScrollChange?.({
          scrollTop: event.scrollTop,
          scrollHeight: event.scrollHeight,
          clientHeight: editor.getLayoutInfo().height,
        }))
      }
    })

    return () => {
      disposed = true
      editorRef.current?.dispose()
      editorRef.current = null
      monacoRef.current = null
    }
    // The editor is created once; later changes flow through the refs and the effects below.
  }, [])

  // A new value replaces the model text and puts the viewport back where it
  // was: a log append must not yank a reader who scrolled up.
  useEffect(() => {
    const editor = editorRef.current
    if (!ready || !editor) return
    const next = options.value ?? ""
    if (editor.getValue() === next) return

    const scrollTop = editor.getScrollTop()
    editor.setValue(next)
    editor.setScrollTop(scrollTop)
  }, [options.value, ready])

  // Only the options that changed are sent; Monaco keeps the rest as they are.
  useEffect(() => {
    const editor = editorRef.current
    if (!ready || !editor) return

    const next = options as Record<string, unknown>
    const previous = appliedRef.current
    const changed: Record<string, unknown> = {}
    for (const key of Object.keys(next)) {
      if (CONSTRUCTION_ONLY.has(key)) continue
      if (JSON.stringify(previous[key]) !== JSON.stringify(next[key])) changed[key] = next[key]
    }

    appliedRef.current = next
    if (Object.keys(changed).length > 0) editor.updateOptions(changed)
  })

  return { hostRef, editorRef, monacoRef, ready }
}
