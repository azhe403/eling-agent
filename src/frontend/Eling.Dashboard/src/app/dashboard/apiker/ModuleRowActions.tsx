"use client"

import { FolderPlus, Plus, Settings2, Terminal } from "lucide-react"

import { Button } from "@/components/ui/button"
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu"

type Props = {
  moduleName: string
  /** Keeps the trigger visible with a red dot while the last import has failed. */
  importFailed: boolean
  /** Extra classes from the row: hover reveal, selected state. */
  className?: string
  /** False at the deepest allowed level; the New module item is then hidden. */
  canCreateChild?: boolean
  /** Opens the New module dialog with this module as the parent. */
  onCreateChild: () => void
  /** Opens the New endpoint dialog for this module's root. */
  onCreateEndpoint: () => void
  /** Opens the Import curl dialog targeting this module. */
  onImportCurl: () => void
  /** Opens (or focuses) this module's settings tab. */
  onOpenSettings: () => void
}

/** The gear on a module row: a menu, not a direct jump to the settings tab. */
export function ModuleRowActions({ moduleName, importFailed, className, canCreateChild = true, onCreateChild, onCreateEndpoint, onImportCurl, onOpenSettings }: Props) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={<Button variant="ghost" size="icon-sm" />}
        className={`relative shrink-0 cursor-pointer text-muted-foreground ${className ?? ""}`}
        title={importFailed ? "Module actions: last import failed" : "Module actions"}
        aria-label={`Actions for ${moduleName}${importFailed ? " (last import failed)" : ""}`}
      >
        <Settings2 className="size-3.5" aria-hidden="true" />
        {importFailed && (
          <span className="absolute top-0.5 right-0.5 size-2 rounded-full bg-destructive" aria-hidden="true" />
        )}
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-44">
        {canCreateChild && (
          <DropdownMenuItem className="cursor-pointer" onClick={onCreateChild}>
            <FolderPlus aria-hidden="true" /> New module
          </DropdownMenuItem>
        )}
        <DropdownMenuItem className="cursor-pointer" onClick={onCreateEndpoint}>
          <Plus aria-hidden="true" /> New endpoint
        </DropdownMenuItem>
        <DropdownMenuItem className="cursor-pointer" onClick={onImportCurl}>
          <Terminal aria-hidden="true" /> Import curl
        </DropdownMenuItem>
        <DropdownMenuItem className="cursor-pointer" onClick={onOpenSettings}>
          <Settings2 aria-hidden="true" /> Module settings
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
