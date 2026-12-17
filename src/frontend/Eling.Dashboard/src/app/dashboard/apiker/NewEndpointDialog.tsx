"use client"

import { useState } from "react"
import { TriangleAlert } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"

const METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"]

type Props = {
  moduleName: string
  /** The folder the new endpoint lands in, or null for the module root. */
  folder: string | null
  /** True when the module resolves from a URL source: the request may go out of sync. */
  urlSourceActive: boolean
  /** The last failure, from the page's shared error line. */
  failure: string | null
  /** Resolves when the request was created; a rejection is shown through failure. */
  onCreate: (method: string, path: string, name: string) => Promise<void>
  onClose: () => void
}

/**
 * Adds a hand-written endpoint to a module or one of its folders: a method, a
 * path and an optional name. The request is manual, so a module linked to a URL
 * OpenAPI source warns that a reimport can leave it out of sync - it does not
 * block.
 */
export function NewEndpointDialog({ moduleName, folder, urlSourceActive, failure, onCreate, onClose }: Props) {
  const [method, setMethod] = useState("GET")
  const [path, setPath] = useState("")
  const [name, setName] = useState("")
  const [localFailure, setLocalFailure] = useState<string | null>(null)

  const submit = () => {
    if (!path.trim()) {
      setLocalFailure("Enter a path")
      return
    }
    setLocalFailure(null)
    void onCreate(method, path.trim(), name.trim())
  }

  const shown = localFailure ?? failure
  const where = folder ? `${moduleName} / ${folder}` : moduleName

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onClose() }}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>New endpoint</DialogTitle>
          <DialogDescription>
            Add a hand-written request to {where}. Headers and body can be edited once its tab is open.
          </DialogDescription>
        </DialogHeader>
        <div className="grid gap-2">
          {shown && <p role="alert" className="text-sm text-destructive">{shown}</p>}
          <Label htmlFor="apiker-new-endpoint-method" className="text-xs font-normal text-muted-foreground">Method</Label>
          <Select value={method} onValueChange={(value) => setMethod(value ?? "GET")}>
            <SelectTrigger id="apiker-new-endpoint-method" className="w-40 cursor-pointer" aria-label="Method">
              <SelectValue>{() => method}</SelectValue>
            </SelectTrigger>
            <SelectContent>
              {METHODS.map((value) => (
                <SelectItem key={value} value={value} className="cursor-pointer">{value}</SelectItem>
              ))}
            </SelectContent>
          </Select>
          <Label htmlFor="apiker-new-endpoint-path" className="text-xs font-normal text-muted-foreground">Path</Label>
          <Input
            id="apiker-new-endpoint-path"
            value={path}
            onChange={(e) => { setLocalFailure(null); setPath(e.target.value) }}
            placeholder="/v1/orders"
            className="font-mono"
            onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); submit() } }}
          />
          <Label htmlFor="apiker-new-endpoint-name" className="text-xs font-normal text-muted-foreground">
            Name (optional)
          </Label>
          <Input
            id="apiker-new-endpoint-name"
            value={name}
            onChange={(e) => setName(e.target.value)}
            placeholder="Defaults to METHOD path"
          />
          {urlSourceActive && (
            <p
              role="alert"
              className="flex items-start gap-2 rounded-md border border-amber-500/40 bg-amber-500/10 px-3 py-2 text-xs text-amber-700 dark:text-amber-400"
            >
              <TriangleAlert className="mt-0.5 size-3.5 shrink-0" aria-hidden="true" />
              <span>
                {moduleName} is linked to an OpenAPI URL source. This manual endpoint is not part of
                that document, so a reimport can leave it out of sync or remove it. It is still saved.
              </span>
            </p>
          )}
        </div>
        <DialogFooter>
          <Button variant="outline" onClick={onClose} className="cursor-pointer">Cancel</Button>
          <Button onClick={submit} className="cursor-pointer">Add endpoint</Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
