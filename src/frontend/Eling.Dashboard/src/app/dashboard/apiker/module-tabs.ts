// Request and scratch ids never contain a colon, so the prefix cannot collide.
const PREFIX = "module:"

export const moduleTabId = (moduleId: string) => PREFIX + moduleId
export const isModuleTab = (tabId: string) => tabId.startsWith(PREFIX)
