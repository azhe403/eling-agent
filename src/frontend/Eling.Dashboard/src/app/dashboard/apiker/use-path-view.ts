import { useCallback, useEffect, useRef, useState } from "react"

import { apikerApi, type ApikerPathParam, type ApikerPathView, type ApikerPathViewRequest, type ApikerQueryInPath } from "./apiker-client"
import { draftRequest, rowsRequest } from "./query-in-path"

/**
 * The stored path as the server shapes it (storedView), the shape on screen
 * (view, after a draft or row change was applied) and the unsaved draft in the
 * path field. Typing asks nothing; applyDraft and applyRows ask the path view.
 * An answer that arrives after a newer edit or a Cancel is ignored.
 */
export function usePathView(stored: string, setting: ApikerQueryInPath) {
  const [storedView, setStoredView] = useState<ApikerPathView | null>(null)
  const [view, setView] = useState<ApikerPathView | null>(null)
  const [draft, setDraft] = useState(stored)
  const [error, setError] = useState<string | null>(null)
  const storedSeen = useRef<string | null>(null)
  const latest = useRef(0)

  useEffect(() => {
    let live = true
    const storedChanged = storedSeen.current !== stored
    storedSeen.current = stored
    if (storedChanged) latest.current++
    apikerApi.pathView({ pathOrUrl: stored }).then((next) => {
      if (!live) return
      setStoredView(next)
      setError(null)
      // A setting change keeps an unsaved draft and shape until Save or Cancel.
      if (storedChanged) {
        setView(next)
        setDraft(next.path)
      }
    }, (cause: unknown) => {
      if (live) setError(cause instanceof Error ? cause.message : "Could not shape the path")
    })
    return () => { live = false }
  }, [stored, setting])

  // Resolves to null when a newer edit or a Cancel has superseded this request.
  const apply = useCallback(async (req: ApikerPathViewRequest): Promise<ApikerPathView | null> => {
    const token = ++latest.current
    try {
      const next = await apikerApi.pathView(req)
      if (token !== latest.current) return null
      setView(next)
      setDraft(next.path)
      setError(null)
      return next
    } catch (cause) {
      if (token === latest.current) setError(cause instanceof Error ? cause.message : "Could not shape the path")
      throw cause
    }
  }, [])

  /** Applies the typed draft; null before the view has loaded or when superseded. */
  const applyDraft = async (): Promise<ApikerPathView | null> => {
    if (view === null) return null
    if (draft === view.path) return view
    return apply(draftRequest(draft, setting, view))
  }

  /** Recomposes the path from new rows, the path itself staying as it is. */
  const applyRows = async (params: ApikerPathParam[]): Promise<void> => {
    if (view === null) return
    await apply(rowsRequest(view, params))
  }

  /** Drops the draft and every edit: back to the stored path, synchronously. */
  const cancel = useCallback(() => {
    latest.current++
    setView(storedView)
    setDraft(storedView?.path ?? stored)
    setError(null)
  }, [storedView, stored])

  return { view, storedView, draft, setDraft, error, applyDraft, applyRows, cancel }
}
