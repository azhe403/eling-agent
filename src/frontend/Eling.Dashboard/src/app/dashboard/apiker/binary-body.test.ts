import { describe, expect, it } from "vitest"

import {
  binaryKind,
  contentTypeOf,
  decodeBase64,
  downloadFileName,
  formatBytes,
  headerValue,
  hexPreview,
} from "./binary-body"

const base64 = (bytes: number[]) => Buffer.from(bytes).toString("base64")

describe("binary response helpers", () => {
  it("finds a header whatever its casing, and says when it is missing", () => {
    expect(headerValue({ "Content-Type": "image/png" }, "content-type")).toBe("image/png")
    expect(headerValue({ "content-type": " image/png " }, "Content-Type")).toBe("image/png")
    expect(headerValue({ "Content-Type": "" }, "content-type")).toBeNull()
    expect(headerValue({}, "content-type")).toBeNull()
  })

  it("keeps the content type parameters for the blob", () => {
    expect(contentTypeOf({ "Content-Type": "image/png; charset=binary" })).toBe("image/png; charset=binary")
    expect(contentTypeOf({})).toBeNull()
  })

  it("picks image, pdf or the metadata card", () => {
    expect(binaryKind("image/png")).toBe("image")
    expect(binaryKind("image/svg+xml; charset=utf-8")).toBe("image")
    expect(binaryKind("application/pdf")).toBe("pdf")
    expect(binaryKind("application/pdf; charset=binary")).toBe("pdf")
    expect(binaryKind("application/octet-stream")).toBe("other")
    expect(binaryKind(null)).toBe("other")
  })

  it("decodes base64 back to the exact bytes, including zeros and high bytes", () => {
    const bytes = [0x00, 0xff, 0xfe, 0x01, 0x80]
    expect([...decodeBase64(base64(bytes))]).toEqual(bytes)
    expect([...decodeBase64("")]).toEqual([])
  })

  it("formats a byte count by its scale", () => {
    expect(formatBytes(0)).toBe("0 B")
    expect(formatBytes(512)).toBe("512 B")
    expect(formatBytes(1024)).toBe("1 KB")
    expect(formatBytes(1536)).toBe("1.5 KB")
    expect(formatBytes(262144)).toBe("256 KB")
    expect(formatBytes(1024 * 1024)).toBe("1 MB")
  })

  it("takes the download name from the server, else from the type and status", () => {
    expect(downloadFileName('attachment; filename="photo.png"', "image/png", 200)).toBe("photo.png")
    expect(downloadFileName("attachment; filename*=UTF-8''na%C3%AFve.txt", "text/plain", 200)).toBe("naïve.txt")
    expect(downloadFileName(null, "image/png", 201)).toBe("response-201.png")
    expect(downloadFileName(null, "image/svg+xml", 200)).toBe("response-200.svg")
    expect(downloadFileName(null, "application/pdf", 200)).toBe("response-200.pdf")
    expect(downloadFileName(null, "application/octet-stream", 500)).toBe("response-500.bin")
    expect(downloadFileName(null, null, 404)).toBe("response-404.bin")
  })

  it("dumps a hex preview with offsets and printable text", () => {
    const dump = hexPreview(new Uint8Array(Buffer.from("Hello")))
    expect(dump).toContain("48 65 6c 6c 6f")
    expect(dump).toContain("Hello")
    expect(dump).toContain("00000000")

    const long = hexPreview(new Uint8Array(32), 16)
    expect(long).toContain("… 16 more bytes")
    expect(long.split("\n")).toHaveLength(2)
  })
})
