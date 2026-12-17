/**
 * Pure helpers for the binary response viewer: they read the headers, decode
 * the exact bytes and pick what the panel shows. Nothing here touches the DOM,
 * so each rule is tested without a browser.
 */

export type BinaryKind = "image" | "pdf" | "other"

/** One header's value from a response header map, case-insensitive; null when absent. */
export function headerValue(headers: Record<string, string>, name: string): string | null {
  const wanted = name.toLowerCase()
  for (const [header, value] of Object.entries(headers)) {
    if (header.toLowerCase() === wanted) {
      const trimmed = value.trim()
      return trimmed === "" ? null : trimmed
    }
  }
  return null
}

/** The response's Content-Type, as sent (parameters kept); null when absent. */
export function contentTypeOf(headers: Record<string, string>): string | null {
  return headerValue(headers, "content-type")
}

/** Picks the viewer: images render, PDFs embed, anything else is a metadata card. */
export function binaryKind(contentType: string | null): BinaryKind {
  const type = (contentType ?? "").split(";")[0].trim().toLowerCase()
  if (type.startsWith("image/")) return "image"
  if (type === "application/pdf") return "pdf"
  return "other"
}

/** Decodes standard base64 into the exact bytes it spells; throws on invalid input. */
export function decodeBase64(value: string): Uint8Array {
  const binary = atob(value)
  const bytes = new Uint8Array(binary.length)
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i)
  return bytes
}

/** A byte count a person can read: 12 B, 1.5 KB, 256 KB, 2.3 MB. */
export function formatBytes(count: number): string {
  if (count < 1024) return `${count} B`
  const units = ["KB", "MB", "GB", "TB"]
  let value = count / 1024
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024
    unit++
  }
  return `${value >= 100 ? Math.round(value) : Number(value.toFixed(1))} ${units[unit]}`
}

const EXTENSIONS: Record<string, string> = {
  "application/gzip": "gz",
  "application/json": "json",
  "application/pdf": "pdf",
  "application/x-gzip": "gz",
  "application/x-tar": "tar",
  "application/xml": "xml",
  "application/zip": "zip",
  "text/css": "css",
  "text/csv": "csv",
  "text/html": "html",
  "text/plain": "txt",
}

/** The name a download gets: the server's, else one made from the type and status. */
export function downloadFileName(
  contentDisposition: string | null,
  contentType: string | null,
  statusCode: number,
): string {
  const star = contentDisposition?.match(/filename\*\s*=\s*(?:UTF-8'')?([^;]+)/i)?.[1]
  const plain = contentDisposition?.match(/filename\s*=\s*"?([^";]+)"?/i)?.[1]
  const named = (star ?? plain)?.trim()
  if (named) {
    try {
      return decodeURIComponent(named)
    } catch {
      // A literal percent or a broken escape is kept as the server wrote it.
      return named
    }
  }
  const type = (contentType ?? "").split(";")[0].trim().toLowerCase()
  const extension = EXTENSIONS[type]
    ?? (type.startsWith("image/") ? type.slice("image/".length).split("+")[0] : "bin")
  return `response-${statusCode}.${extension}`
}

/** Up to `limit` bytes as an offset / hex / printable-ASCII dump, one line per 16 bytes. */
export function hexPreview(bytes: Uint8Array, limit = 128): string {
  const lines: string[] = []
  const end = Math.min(bytes.length, limit)
  for (let offset = 0; offset < end; offset += 16) {
    const row = bytes.subarray(offset, Math.min(offset + 16, end))
    const hex = Array.from(row, (byte) => byte.toString(16).padStart(2, "0")).join(" ").padEnd(47)
    const ascii = Array.from(row, (byte) => (byte >= 32 && byte < 127 ? String.fromCharCode(byte) : ".")).join("")
    lines.push(`${offset.toString(16).padStart(8, "0")}  ${hex}  ${ascii}`)
  }
  if (bytes.length > end) lines.push(`… ${bytes.length - end} more bytes`)
  return lines.join("\n")
}
