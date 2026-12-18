import { fireEvent, render, screen, waitFor } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { SourceTrackingNotice } from "./SourceTrackingNotice"

describe("SourceTrackingNotice", () => {
  it("says a tracked request can be overwritten and detaches it", async () => {
    const onDetach = vi.fn().mockResolvedValue(undefined)
    render(<SourceTrackingNotice onDetach={onDetach} onRevert={vi.fn()} />)

    expect(screen.getByText(/changes can be overwritten on the next reimport/)).toBeTruthy()
    fireEvent.click(screen.getByRole("button", { name: "Detach from source" }))

    await waitFor(() => expect(onDetach).toHaveBeenCalledOnce())
  })

  it("reverts to the source's definition", async () => {
    const onRevert = vi.fn().mockResolvedValue(undefined)
    render(<SourceTrackingNotice onDetach={vi.fn()} onRevert={onRevert} />)

    fireEvent.click(screen.getByRole("button", { name: "Revert to spec" }))

    await waitFor(() => expect(onRevert).toHaveBeenCalledOnce())
  })

  it("keeps a failure inside the notice", async () => {
    const onDetach = vi.fn().mockRejectedValue(new Error("the source no longer declares this operation"))
    render(<SourceTrackingNotice onDetach={onDetach} onRevert={vi.fn()} />)

    fireEvent.click(screen.getByRole("button", { name: "Detach from source" }))

    expect((await screen.findByRole("alert")).textContent)
      .toContain("the source no longer declares this operation")
  })
})
