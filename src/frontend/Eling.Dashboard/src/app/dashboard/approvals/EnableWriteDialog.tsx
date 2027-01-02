"use client"

import { useState } from "react"

import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Label } from "@/components/ui/label"

import type { ApprovalConnection } from "./approvals-client"

/** The agent write permissions the Databases form edits. */
export type WritePermissions = {
  allowAgentInsert: boolean
  allowAgentUpdate: boolean
  allowAgentDelete: boolean
  allowAgentDdl: boolean
  allowAgentDrop: boolean
}

/** The RabbitMQ permissions the Databases form edits. */
export type RabbitMqPermissions = {
  allowRabbitMqPublish: boolean
  allowRabbitMqConsume: boolean
}

/** The Redis mutation permissions the Databases form edits. */
export type RedisPermissions = {
  allowRedisSet: boolean
  allowRedisExpire: boolean
  allowRedisDelete: boolean
}

const RABBITMQ_PERMISSIONS: Array<{ key: keyof RabbitMqPermissions; label: string }> = [
  { key: "allowRabbitMqPublish", label: "Publish" },
  { key: "allowRabbitMqConsume", label: "Consume" },
]

const REDIS_PERMISSIONS: Array<{ key: keyof RedisPermissions; label: string }> = [
  { key: "allowRedisSet", label: "Set" },
  { key: "allowRedisExpire", label: "Expire" },
  { key: "allowRedisDelete", label: "Delete" },
]

const PERMISSIONS: Array<{ key: keyof WritePermissions; label: string }> = [
  { key: "allowAgentInsert", label: "Insert" },
  { key: "allowAgentUpdate", label: "Update" },
  { key: "allowAgentDelete", label: "Delete" },
  { key: "allowAgentDdl", label: "Create / alter" },
  { key: "allowAgentDrop", label: "Drop" },
]

/** MongoDB has document writes only. */
const DOCUMENT_PERMISSIONS = PERMISSIONS.filter(({ key }) => key !== "allowAgentDdl" && key !== "allowAgentDrop")

type Props = {
  connection: ApprovalConnection
  busy: boolean
  failure: string | null
  onCancel: () => void
  /** `clearReadOnly` is true when the connection is read-only and confirming turns that off too. */
  onConfirm: (permissions: WritePermissions | RabbitMqPermissions | RedisPermissions, clearReadOnly: boolean) => void
}

/**
 * Enables agent writes on one connection from the Approvals page: the same
 * per-operation switches the Databases form has, starting from what the
 * connection already allows, with the risk spelled out before confirming.
 */
export function EnableWriteDialog({ connection, busy, failure, onCancel, onConfirm }: Props) {
  const redis = connection.provider === "Redis"
  const rabbitMq = connection.provider === "RabbitMq"
  const [permissions, setPermissions] = useState<WritePermissions>({
    allowAgentInsert: connection.allowAgentInsert ?? false,
    allowAgentUpdate: connection.allowAgentUpdate ?? false,
    allowAgentDelete: connection.allowAgentDelete ?? false,
    allowAgentDdl: connection.allowAgentDdl ?? false,
    allowAgentDrop: connection.allowAgentDrop ?? false,
  })
  const [rabbitPermissions, setRabbitPermissions] = useState<RabbitMqPermissions>({
    allowRabbitMqPublish: connection.allowRabbitMqPublish ?? false,
    allowRabbitMqConsume: connection.allowRabbitMqConsume ?? false,
  })
  const [redisPermissions, setRedisPermissions] = useState<RedisPermissions>({
    allowRedisSet: connection.allowRedisSet ?? false,
    allowRedisExpire: connection.allowRedisExpire ?? false,
    allowRedisDelete: connection.allowRedisDelete ?? false,
  })

  const toggle = (key: keyof WritePermissions, on: boolean) =>
    setPermissions((current) => ({ ...current, [key]: on }))

  const toggleRabbitMq = (key: keyof RabbitMqPermissions, on: boolean) =>
    setRabbitPermissions((current) => ({ ...current, [key]: on }))

  const toggleRedis = (key: keyof RedisPermissions, on: boolean) =>
    setRedisPermissions((current) => ({ ...current, [key]: on }))

  // One list of switches for whichever provider the connection is.
  const boxes: Array<{ key: string; label: string; checked: boolean; onChange: (on: boolean) => void }> = redis
    ? REDIS_PERMISSIONS.map(({ key, label }) => ({
        key,
        label,
        checked: redisPermissions[key],
        onChange: (on) => toggleRedis(key, on),
      }))
    : rabbitMq
      ? RABBITMQ_PERMISSIONS.map(({ key, label }) => ({
          key,
          label,
          checked: rabbitPermissions[key],
          onChange: (on) => toggleRabbitMq(key, on),
        }))
      : (connection.provider === "MongoDb" ? DOCUMENT_PERMISSIONS : PERMISSIONS).map(({ key, label }) => ({
          key,
          label,
          checked: permissions[key],
          onChange: (on) => toggle(key, on),
        }))

  const description = redis
    ? "Agents may then set, expire or delete one exact key at a time on this connection. Each call still waits for your approval unless you open an auto-allow grant; a granted operation runs without you seeing the key first, and a granted delete removes it without asking. A read-only connection refuses every change, whatever is enabled here."
    : rabbitMq
      ? "Agents may then publish to queues and exchanges on this connection, and consume from queues. Each publish still waits for your approval unless you open an auto-allow grant. A consume always waits for your approval, and its messages are removed once read."
      : "Agents may then run these operations on the connection. Each call still waits for your approval unless you open an auto-allow grant - and with a grant the agent writes without you seeing the statement first."

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onCancel() }}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Enable write access for {connection.name}?</DialogTitle>
          <DialogDescription>{description}</DialogDescription>
          {connection.readOnly && (
            <p role="note" className="text-sm font-medium text-amber-700 dark:text-amber-400">
              This connection is read-only. Confirming also turns off Read-only for {connection.name}, so these switches can take effect.
            </p>
          )}
        </DialogHeader>
        <div className="grid gap-2">
          {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
          {boxes.map(({ key, label, checked, onChange }) => (
            <Label key={key} className="flex items-center gap-2 font-normal">
              <Checkbox
                checked={checked}
                onCheckedChange={(on) => onChange(Boolean(on))}
                aria-label={label}
              />
              <span className="text-sm">{label}</span>
            </Label>
          ))}
        </div>
        <DialogFooter>
          <Button variant="outline" className="cursor-pointer" onClick={onCancel} disabled={busy}>
            Cancel
          </Button>
          <Button
            className="cursor-pointer"
            onClick={() =>
              onConfirm(redis ? redisPermissions : rabbitMq ? rabbitPermissions : permissions, connection.readOnly === true)
            }
            disabled={busy || !boxes.some((box) => box.checked)}
          >

            {busy ? "Saving" : "Enable writes"}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
