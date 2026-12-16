"use client"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Switch } from "@/components/ui/switch"

import type { ApikerSpecSource } from "./apiker-client"
import { formatTime } from "./source-format"
import { MIN_SCHEDULE_MINUTES } from "./source-schedule"

type Props = {
  specs: ApikerSpecSource[]
  scheduled: boolean
  interval: string
  intervalValid: boolean
  scheduleChanged: boolean
  sharedEnabled: boolean
  busy: boolean
  onScheduledChange: (enabled: boolean) => void
  onIntervalChange: (interval: string) => void
  onSave: () => void
}

/**
 * The one auto-reimport schedule every URL source of the module shares. The
 * parent holds the draft so an unsaved edit can mark the panel dirty.
 */
export function SourceScheduleForm({
  specs,
  scheduled,
  interval,
  intervalValid,
  scheduleChanged,
  sharedEnabled,
  busy,
  onScheduledChange,
  onIntervalChange,
  onSave,
}: Props) {
  if (!specs.some((s) => s.kind === "url")) return null

  return (
    <div className="flex flex-col gap-3 border-t pt-4">
      <p className="text-sm font-medium">Auto reimport - all sources</p>
      <p className="text-xs text-muted-foreground">
        One schedule for every URL source of this module. Last run{" "}
        {formatTime(specs.find((s) => s.lastRunAt)?.lastRunAt ?? null)}.
      </p>
      <Label className="cursor-pointer justify-between font-normal">
        Auto reimport
        <Switch
          className="cursor-pointer"
          checked={scheduled}
          onCheckedChange={onScheduledChange}
        />
      </Label>
      <div className="flex flex-wrap items-center gap-2">
        <Label className="font-normal">
          Every
          <Input
            type="number"
            min={MIN_SCHEDULE_MINUTES}
            className="w-24"
            value={interval}
            disabled={!scheduled}
            aria-invalid={scheduled && !intervalValid}
            onChange={(e) => onIntervalChange(e.target.value)}
          />
          minutes
        </Label>
        <Button
          variant="outline"
          className="ml-auto cursor-pointer"
          disabled={busy || !scheduleChanged || (scheduled && !intervalValid)}
          onClick={onSave}
        >
          Save schedule
        </Button>
      </div>
      <p className="text-xs text-muted-foreground">
        {sharedEnabled
          ? `Next run ${formatTime(specs.find((s) => s.nextRunAt)?.nextRunAt ?? null)}. Host rules apply to automatic runs.`
          : `Off. Minimum interval is ${MIN_SCHEDULE_MINUTES} minutes.`}
      </p>
    </div>
  )
}
