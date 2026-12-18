import { fireEvent, render, screen, waitFor } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { SourceTrackingNotice } from "./SourceTrackingNotice"

const openMenu = () => fireEvent.click(screen.getByRole("button", { name: "Source actions" }))

describe("SourceTrackingNotice", () => {
  it("shows no warning on a clean tab but keeps the actions in the menu", async () => {
    const onDetach = vi.fn().mockResolvedValue(undefined)
    render(<SourceTrackingNotice dirty={false} onDetach={onDetach} onRevert={vi.fn()} />)

    expect(screen.queryByText(/changes can be overwritten/)).toBeNull()
    openMenu()
    fireEvent.click(screen.getByText("Detach from source"))

    await waitFor(() => expect(onDetach).toHaveBeenCalledOnce())
  })

  it("warns once the tab has local edits", () => {
    render(<SourceTrackingNotice dirty onDetach={vi.fn()} onRevert={vi.fn()} />)

    expect(screen.getByText(/changes can be overwritten on the next reimport/)).toBeTruthy()
  })

  it("reverts to the source's definition", async () => {
    const onRevert = vi.fn().mockResolvedValue(undefined)
    render(<SourceTrackingNotice dirty onDetach={vi.fn()} onRevert={onRevert} />)

    openMenu()
    fireEvent.click(screen.getByText("Revert to spec"))

    await waitFor(() => expect(onRevert).toHaveBeenCalledOnce())
  })

  it("keeps a failure inside the notice", async () => {
    const onDetach = vi.fn().mockRejectedValue(new Error("the source no longer declares this operation"))
    render(<SourceTrackingNotice dirty onDetach={onDetach} onRevert={vi.fn()} />)

    openMenu()
    fireEvent.click(screen.getByText("Detach from source"))

    expect((await screen.findByRole("alert")).textContent)
      .toContain("the source no longer declares this operation")
  })
})
