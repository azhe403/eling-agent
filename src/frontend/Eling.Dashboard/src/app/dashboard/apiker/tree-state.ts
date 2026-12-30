import type { ApikerTreeState, ApikerTreeStateChange } from "./apiker-client"

/** Modules start open and every folder starts closed, so an empty position is the default. */
export const EMPTY_TREE_STATE: ApikerTreeState = {
  collapsedModules: [],
  openFolders: [],
  openScratchFolders: [],
  scratchCollapsed: false,
}

/** The change the server makes, applied to the page before the save returns. */
export function applyTreeChange(state: ApikerTreeState, change: ApikerTreeStateChange): ApikerTreeState {
  const withKey = (keys: string[], member: boolean) => {
    const rest = keys.filter((key) => key !== change.key)
    return member && change.key !== undefined ? [...rest, change.key] : rest
  }
  switch (change.section) {
    case "scratchCollapsed":
      return { ...state, scratchCollapsed: !change.open }
    case "collapsedModules":
      return { ...state, collapsedModules: withKey(state.collapsedModules, !change.open) }
    case "openFolders":
      return { ...state, openFolders: withKey(state.openFolders, change.open) }
    case "openScratchFolders":
      return { ...state, openScratchFolders: withKey(state.openScratchFolders, change.open) }
  }
}
