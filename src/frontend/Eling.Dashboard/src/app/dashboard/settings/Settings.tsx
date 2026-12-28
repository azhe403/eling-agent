"use client"

import { useRouter, useSearchParams } from "next/navigation"

import { DashboardHeader } from "@/components/dashboard-header"
import { Button } from "@/components/ui/button"
import { DataBackupCard } from "./DataBackupCard"
import { LogsCard } from "./LogsCard"
import { ProvidersCard } from "./ProvidersCard"
import { UpdatesCard } from "./UpdatesCard"

const SECTIONS = [
  { id: "providers", label: "AI Providers" },
  { id: "logs", label: "Logs" },
  { id: "backup", label: "Data backup" },
  { id: "updates", label: "Updates" },
] as const

export type SettingsSection = (typeof SECTIONS)[number]["id"]

/** Unknown or missing values fall back to Logs, so a stale link still opens a page. */
export function asSettingsSection(value: string | null): SettingsSection {
  return SECTIONS.find((s) => s.id === value)?.id ?? "logs"
}

export function Settings() {
  const router = useRouter()
  const section = asSettingsSection(useSearchParams().get("section"))

  // A push, not a replace, so browser back returns to the previous section.
  const select = (next: SettingsSection) => {
    if (next === section) return
    router.push(`/dashboard/settings?section=${next}`, { scroll: false })
  }

  return (
    <>
      <DashboardHeader label="Settings" />

      <div className="flex w-full flex-1 flex-col gap-4 p-4 md:flex-row md:items-start">
        <nav
          aria-label="Settings sections"
          className="flex shrink-0 flex-row gap-1 overflow-x-auto md:w-44 md:flex-col"
        >
          {SECTIONS.map((s) => {
            const active = s.id === section
            return (
              <Button
                key={s.id}
                variant={active ? "secondary" : "ghost"}
                className="justify-start"
                aria-current={active ? "page" : undefined}
                onClick={() => select(s.id)}
              >
                {s.label}
              </Button>
            )
          })}
        </nav>

        {/* Panels stay mounted while hidden, so a running install or backup keeps its state. */}
        <div className="flex min-w-0 flex-1 flex-col gap-4 md:max-w-2xl">
          <div hidden={section !== "providers"}>
            <ProvidersCard />
          </div>
          <div hidden={section !== "logs"}>
            <LogsCard />
          </div>
          <div hidden={section !== "backup"}>
            <DataBackupCard />
          </div>
          <div hidden={section !== "updates"}>
            <UpdatesCard />
          </div>
        </div>
      </div>
    </>
  )
}
