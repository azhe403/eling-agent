import { render, screen, fireEvent } from "@testing-library/react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { Settings, asSettingsSection } from "./Settings"

const nav = vi.hoisted(() => ({ push: vi.fn(), section: null as string | null }))

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: nav.push, replace: vi.fn() }),
  useSearchParams: () => new URLSearchParams(nav.section === null ? "" : `section=${nav.section}`),
}))

vi.mock("@/components/dashboard-header", () => ({
  DashboardHeader: ({ label }: { label: string }) => <div>{label}</div>,
}))

vi.mock("./ProvidersCard", () => ({ ProvidersCard: () => <div>providers panel</div> }))
vi.mock("./LogsCard", () => ({ LogsCard: () => <div>logs panel</div> }))
vi.mock("./DataBackupCard", () => ({ DataBackupCard: () => <div>backup panel</div> }))
vi.mock("./UpdatesCard", () => ({ UpdatesCard: () => <div>updates panel</div> }))

function panelHidden(text: string): boolean {
  return screen.getByText(text).closest("[hidden]") !== null
}

describe("asSettingsSection", () => {
  it("accepts the four sections and falls back to logs otherwise", () => {
    expect(asSettingsSection("providers")).toBe("providers")
    expect(asSettingsSection("backup")).toBe("backup")
    expect(asSettingsSection("updates")).toBe("updates")
    expect(asSettingsSection("logs")).toBe("logs")
    expect(asSettingsSection("app")).toBe("logs")
    expect(asSettingsSection("")).toBe("logs")
    expect(asSettingsSection(null)).toBe("logs")
  })
})

describe("Settings", () => {
  beforeEach(() => {
    nav.push.mockClear()
    nav.section = null
  })

  it("lists AI Providers first, then Logs, Data backup and Updates", () => {
    render(<Settings />)
    const links = screen.getAllByRole("button").map((b) => b.textContent)
    expect(links).toEqual(["AI Providers", "Logs", "Data backup", "Updates"])
  })

  it("shows the AI Providers section named in the URL", () => {
    nav.section = "providers"
    render(<Settings />)
    expect(panelHidden("providers panel")).toBe(false)
    expect(panelHidden("logs panel")).toBe(true)
  })

  it("opens Logs when the URL has no section", () => {
    render(<Settings />)
    expect(panelHidden("logs panel")).toBe(false)
    expect(panelHidden("backup panel")).toBe(true)
    expect(screen.getByRole("button", { name: "Logs" }).getAttribute("aria-current")).toBe("page")
  })

  it("shows the section named in the URL and keeps the others mounted", () => {
    nav.section = "updates"
    render(<Settings />)
    expect(panelHidden("updates panel")).toBe(false)
    expect(panelHidden("logs panel")).toBe(true)
    expect(screen.getByText("logs panel")).toBeTruthy()
  })

  it("falls back to Logs for an unknown section", () => {
    nav.section = "app"
    render(<Settings />)
    expect(panelHidden("logs panel")).toBe(false)
  })

  it("pushes a history entry when another section is picked", () => {
    render(<Settings />)
    fireEvent.click(screen.getByRole("button", { name: "Updates" }))
    expect(nav.push).toHaveBeenCalledWith("/dashboard/settings?section=updates", { scroll: false })
  })

  it("does nothing when the current section is picked again", () => {
    render(<Settings />)
    fireEvent.click(screen.getByRole("button", { name: "Logs" }))
    expect(nav.push).not.toHaveBeenCalled()
  })
})
