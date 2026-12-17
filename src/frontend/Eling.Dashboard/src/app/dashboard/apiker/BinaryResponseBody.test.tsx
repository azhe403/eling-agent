import { render, screen } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { BinaryResponseBody } from "./BinaryResponseBody"

const base64 = (bytes: number[]) => Buffer.from(bytes).toString("base64")

const pngBytes = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]

/** Reads a Blob's bytes without assuming Blob.arrayBuffer exists in jsdom. */
const readBlob = (blob: Blob) => new Promise<Uint8Array>((resolve, reject) => {
  const reader = new FileReader()
  reader.onload = () => resolve(new Uint8Array(reader.result as ArrayBuffer))
  reader.onerror = () => reject(reader.error)
  reader.readAsArrayBuffer(blob)
})

describe("BinaryResponseBody", () => {
  let created: Blob[]
  let revoked: string[]

  beforeEach(() => {
    created = []
    revoked = []
    let next = 0
    URL.createObjectURL = vi.fn((blob: Blob) => {
      created.push(blob)
      next += 1
      return `blob:mock-${next}`
    }) as typeof URL.createObjectURL
    URL.revokeObjectURL = vi.fn((url: string) => {
      revoked.push(url)
    }) as typeof URL.revokeObjectURL
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  it("renders an image from the exact bytes and keeps them for the download", async () => {
    render(
      <BinaryResponseBody
        bodyBase64={base64(pngBytes)}
        headers={{ "Content-Type": "image/png" }}
        statusCode={200}
        reasonPhrase="OK"
        truncated={false}
      />,
    )

    const image = screen.getByRole("img", { name: /image\/png/ })
    expect(image.getAttribute("src")).toBe("blob:mock-1")
    expect(screen.getByText("image/png")).toBeTruthy()
    expect(screen.getByText("8 B")).toBeTruthy()
    expect(screen.getByRole("link", { name: /Download/ }).getAttribute("download")).toBe("response-200.png")

    const blob = created[0]
    expect(blob.type).toBe("image/png")
    expect([...(await readBlob(blob))]).toEqual(pngBytes)
  })

  it("embeds a PDF response and offers it for opening", () => {
    const { container } = render(
      <BinaryResponseBody
        bodyBase64={base64([0x25, 0x50, 0x44, 0x46])}
        headers={{ "content-type": "application/pdf" }}
        statusCode={200}
        reasonPhrase="OK"
        truncated={false}
      />,
    )

    const embed = container.querySelector("embed")
    expect(embed?.getAttribute("type")).toBe("application/pdf")
    expect(embed?.getAttribute("src")).toBe("blob:mock-1")
    expect(screen.getByRole("link", { name: /Open/ }).getAttribute("href")).toBe("blob:mock-1")
  })

  it("shows a metadata card with a hex preview for other binary types", () => {
    render(
      <BinaryResponseBody
        bodyBase64={base64([0x00, 0x01, 0xff])}
        headers={{
          "Content-Type": "application/octet-stream",
          "Content-Disposition": 'attachment; filename="data.bin"',
        }}
        statusCode={200}
        reasonPhrase="OK"
        truncated={false}
      />,
    )

    expect(screen.getByText(/00 01 ff/)).toBeTruthy()
    expect(screen.getByText("3 B")).toBeTruthy()
    expect(screen.getByText("application/octet-stream")).toBeTruthy()
    expect(screen.getByText("200 OK")).toBeTruthy()
    expect(screen.getByRole("link", { name: /Download/ }).getAttribute("download")).toBe("data.bin")
  })

  it("says when the body was truncated", () => {
    render(
      <BinaryResponseBody
        bodyBase64={base64([1, 2, 3])}
        headers={{ "Content-Type": "application/octet-stream" }}
        statusCode={200}
        reasonPhrase="OK"
        truncated
      />,
    )

    expect(screen.getByText(/Truncated: only the first part/)).toBeTruthy()
  })

  it("reports a body that is not valid base64 instead of rendering garbage", () => {
    const warn = vi.spyOn(console, "warn").mockImplementation(() => {})
    render(
      <BinaryResponseBody
        bodyBase64="!!!not-base64!!!"
        headers={{ "Content-Type": "image/png" }}
        statusCode={200}
        reasonPhrase="OK"
        truncated={false}
      />,
    )

    expect(screen.getByText("The binary body could not be decoded.")).toBeTruthy()
    expect(warn).toHaveBeenCalled()
  })
})
