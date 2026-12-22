"use client"

import { useEffect, useRef, useState } from "react"

import { cn } from "@/lib/utils"

/** The remaining time down to the second, such as "3 h 22 min 14 s". */
export function formatTimeLeft(milliseconds: number): string {
  const total = Math.max(0, Math.ceil(milliseconds / 1000))
  const hours = Math.floor(total / 3600)
  const minutes = Math.floor((total % 3600) / 60)
  const seconds = total % 60
  if (hours > 0) return `${hours} h ${minutes} min ${seconds} s`
  return minutes > 0 ? `${minutes} min ${seconds} s` : `${seconds} s`
}

/**
 * A countdown that ticks every second. It owns its clock, so a tick repaints
 * this text and not the page around it. `onExpired` runs once per deadline.
 */
export function TimeLeft({ expiresAt, onExpired, className }: { expiresAt: string; onExpired?: () => void; className?: string }) {
  const [now, setNow] = useState(() => Date.now())
  const left = new Date(expiresAt).getTime() - now
  const expired = left <= 0

  const notify = useRef(onExpired)
  useEffect(() => {
    notify.current = onExpired
  }, [onExpired])

  useEffect(() => {
    if (expired) {
      notify.current?.()
      return
    }
    const tick = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(tick)
  }, [expired, expiresAt])

  return (
    <span className={cn("text-xs text-muted-foreground tabular-nums", className)}>
      {expired ? "expired" : `${formatTimeLeft(left)} left`}
    </span>
  )
}
