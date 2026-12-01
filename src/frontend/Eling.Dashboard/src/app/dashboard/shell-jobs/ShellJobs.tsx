"use client"

import { SquareTerminal } from "lucide-react"

import { DashboardHeader } from "@/components/dashboard-header"

import { ShellJobsCard } from "./ShellJobsCard"

export function ShellJobs() {
  return (
    <div className="flex h-dvh w-full flex-col overflow-hidden">
      <DashboardHeader label="Shell Jobs" />

      <div className="flex min-h-0 w-full flex-1 flex-col gap-4 p-4">
        <ShellJobsCard />
        <p className="flex items-center gap-2 text-xs leading-relaxed text-muted-foreground">
          <SquareTerminal className="size-4 shrink-0" />
          Start a long-running job from chat with <code>shell_job_start</code>; list and stop them there with{" "}
          <code>shell_job_list</code> and <code>shell_job_stop</code>.
        </p>
      </div>
    </div>
  )
}
