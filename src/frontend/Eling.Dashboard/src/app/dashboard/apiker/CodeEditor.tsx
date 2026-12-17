"use client"

import { useEffect, useRef } from "react"

import { useMonacoEditor } from "@/hooks/use-monaco-editor"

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
 * The Apiker code editor: Monaco through the shared integration hook, with
 * Ctrl+Enter submitting and the value owned by the caller. Long text stays
 * editable; only an absent onChange makes it read-only.
 */
export function CodeEditor({ value, onChange, onSubmit, language = "json", label, height, wrap = true }: Props) {
  const onSubmitRef = useRef(onSubmit)
  const readOnly = onChange === undefined

  useEffect(() => {
    onSubmitRef.current = onSubmit
  }, [onSubmit])

  const { hostRef } = useMonacoEditor(
    {
      value,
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
    },
    {
      onMount: (editor, monaco) =>
        editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter, () => onSubmitRef.current?.()),
      onValueChange: onChange,
    },
  )

  return <div ref={hostRef} style={{ height }} className="w-full overflow-hidden rounded-lg border" />
}
