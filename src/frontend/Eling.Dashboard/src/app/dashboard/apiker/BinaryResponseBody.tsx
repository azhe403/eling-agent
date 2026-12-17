"use client"

import { useEffect, useMemo, useState } from "react"
import { Download, ExternalLink } from "lucide-react"

import { buttonVariants } from "@/components/ui/button"
import { cn } from "@/lib/utils"

import {
  binaryKind,
  contentTypeOf,
  decodeBase64,
  downloadFileName,
  formatBytes,
  headerValue,
  hexPreview,
} from "./binary-body"

type Props = {
  /** The raw response bytes as base64, exactly as the run returned them. */
  bodyBase64: string
  headers: Record<string, string>
  statusCode: number
  reasonPhrase: string
  truncated: boolean
}

/**
 * One binary response: an image renders, a PDF embeds, anything else is a
 * metadata card with a hex preview. Download and Open always point at the same
 * Blob built from the exact bytes, so saving never goes through the text body.
 */
export function BinaryResponseBody({ bodyBase64, headers, statusCode, reasonPhrase, truncated }: Props) {
  const contentType = contentTypeOf(headers)
  const kind = binaryKind(contentType)
  const bytes = useMemo(() => {
    try {
      return decodeBase64(bodyBase64)
    } catch (error) {
      console.warn("Could not decode the binary response body", error)
      return null
    }
  }, [bodyBase64])
  const blob = useMemo(() => {
    if (bytes === null) return null
    // A fresh view over a plain ArrayBuffer: the decoded buffer's type is
    // ArrayBufferLike, which BlobPart does not accept.
    const copy = new Uint8Array(bytes)
    return new Blob([copy], { type: contentType ?? "application/octet-stream" })
  }, [bytes, contentType])
  const [url, setUrl] = useState<string | null>(null)
  useEffect(() => {
    if (blob === null) return
    const next = URL.createObjectURL(blob)
    // The URL is an external handle that only exists after mount, so it has to
    // come back through state; the cleanup below revokes it on change/unmount.
    // eslint-disable-next-line react-hooks/set-state-in-effect -- see above
    setUrl(next)
    return () => URL.revokeObjectURL(next)
  }, [blob])

  if (bytes === null) {
    return <p className="text-sm text-muted-foreground">The binary body could not be decoded.</p>
  }
  if (url === null) {
    return <p className="text-sm text-muted-foreground">Preparing the binary body…</p>
  }

  const name = downloadFileName(headerValue(headers, "content-disposition"), contentType, statusCode)

  return (
    <div className="flex flex-col gap-3">
      {kind === "image" && (
        // A blob URL of the exact response bytes, not an optimizable asset.
        // eslint-disable-next-line @next/next/no-img-element -- see above
        <img
          src={url}
          alt={`Response image (${contentType ?? "unknown type"})`}
          className="max-h-[50svh] max-w-full rounded-lg border object-contain"
        />
      )}
      {kind === "pdf" && (
        <embed src={url} type="application/pdf" aria-label="Response PDF" className="h-[60svh] w-full rounded-lg border" />
      )}
      {kind === "other" && (
        <pre className="max-h-[30svh] overflow-auto rounded-lg bg-muted/50 p-3 font-mono text-xs whitespace-pre">
          {hexPreview(bytes)}
        </pre>
      )}
      <dl className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted-foreground">
        <div>
          <dt className="inline">Content type: </dt>
          <dd className="inline text-foreground">{contentType ?? "unknown"}</dd>
        </div>
        <div>
          <dt className="inline">Size: </dt>
          <dd className="inline text-foreground">{formatBytes(bytes.length)}</dd>
        </div>
        <div>
          <dt className="inline">Status: </dt>
          <dd className="inline text-foreground">{statusCode} {reasonPhrase}</dd>
        </div>
      </dl>
      {truncated && (
        <p className="text-xs text-muted-foreground">
          Truncated: only the first part of the body was kept, so the download is partial.
        </p>
      )}
      <div className="flex flex-wrap gap-2">
        <a className={cn(buttonVariants({ variant: "outline", size: "sm" }))} href={url} download={name}>
          <Download aria-hidden="true" /> Download
        </a>
        <a
          className={cn(buttonVariants({ variant: "outline", size: "sm" }))}
          href={url}
          target="_blank"
          rel="noreferrer"
        >
          <ExternalLink aria-hidden="true" /> Open
        </a>
      </div>
    </div>
  )
}
