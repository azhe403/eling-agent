import { useState } from "react"

import { Input } from "@/components/ui/input"
import { Button } from "@/components/ui/button"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { ConnMode, ElasticsearchDataView, Provider } from "@/app/dashboard/databases/types"
import { showDocumentPermissionOptions, showSqlPermissionOptions } from "@/app/dashboard/databases/utils/connection-helpers"
import { ConnectionFormFields } from "./ConnectionFormFields"

/** The result of a connection test. */
export type TestResult = { ok: boolean; message: string; latencyMs: number }

// Select values for the rows that are not a stored group name. The NUL
// prefix cannot collide with a real folder name.
const NO_GROUP = "\u0000none"
const NEW_GROUP = "\u0000new"

export interface ConnectionFormProps {
  provider: Provider
  mode: ConnMode
  host: string
  port: string
  database: string
  username: string
  password: string
  filePath: string
  connStr: string
  /** The name shown in the title bar; the edit dialog names the connection. */
  title: string
  /** The environment the connection is registered in. */
  environment: string
  /** True when the provider cannot be changed (an existing connection). */
  providerLocked?: boolean
  /** True when the password field keeps the stored password when left blank. */
  passwordKeepsStored?: boolean
  portInvalid: boolean
  /** True when the form holds enough to be submitted. */
  ready: boolean
  testing: boolean
  testResult: TestResult | null
  /** True when the form shows the agent-mutation checkboxes. */
  showMutationOptions?: boolean
  allowAgentMutations?: boolean
  requireApprovalForMutations?: boolean
  /** The per-operation Redis mutation flags; the Redis group shows when mutations are shown. */
  allowRedisSet?: boolean
  allowRedisExpire?: boolean
  allowRedisDelete?: boolean
  /** The name the form shows; the create dialog fills it from the fields. */
  name: string
  group: string
  /** The group names already used by other connections, offered in the picker. */
  groupOptions: string[]
  readOnly: boolean
  allowAgentInsert?: boolean
  allowAgentUpdate?: boolean
  allowAgentDelete?: boolean
  allowAgentDdl?: boolean
  allowAgentDrop?: boolean
  allowRabbitMqPublish?: boolean
  allowRabbitMqConsume?: boolean
  showIndicesAsDataViews?: boolean
  onNameChange: (value: string) => void
  onGroupChange: (value: string) => void
  onReadOnlyChange: (value: boolean) => void
  onAllowAgentInsertChange?: (value: boolean) => void
  onAllowAgentUpdateChange?: (value: boolean) => void
  onAllowAgentDeleteChange?: (value: boolean) => void
  onAllowAgentDdlChange?: (value: boolean) => void
  onAllowAgentDropChange?: (value: boolean) => void
  onAllowRabbitMqPublishChange?: (value: boolean) => void
  onAllowRabbitMqConsumeChange?: (value: boolean) => void
  onShowIndicesAsDataViewsChange?: (value: boolean) => void
  dataViews?: ElasticsearchDataView[]
  onDataViewsChange?: (value: ElasticsearchDataView[]) => void
  onEnvironmentChange: (value: string) => void
  onProviderChange: (value: string | null) => void
  onModeChange: (mode: ConnMode) => void
  onHostChange: (value: string) => void
  onPortChange: (value: string) => void
  onDatabaseChange: (value: string) => void
  onUsernameChange: (value: string) => void
  onPasswordChange: (value: string) => void
  onFilePathChange: (value: string) => void
  onConnStrChange: (value: string) => void
  onAllowAgentMutationsChange: (value: boolean) => void
  onRequireApprovalChange: (value: boolean) => void
  onAllowRedisSetChange?: (value: boolean) => void
  onAllowRedisExpireChange?: (value: boolean) => void
  onAllowRedisDeleteChange?: (value: boolean) => void
  onBrowseFile: () => void
  onTest: () => void
  onSubmit: () => void
  onCancel: () => void
  loadDatabases: () => Promise<string[]>
  serverKey: string
}

export const ConnectionForm = ({
  provider,
  mode,
  host,
  port,
  database,
  username,
  password,
  filePath,
  connStr,
  title,
  environment,
  providerLocked,
  passwordKeepsStored,
  portInvalid,
  ready,
  testing,
  testResult,
  showMutationOptions,
  allowAgentMutations,
  requireApprovalForMutations,
  allowRedisSet,
  allowRedisExpire,
  allowRedisDelete,
  name,
  group,
  groupOptions,
  readOnly,
  allowAgentInsert,
  allowAgentUpdate,
  allowAgentDelete,
  allowAgentDdl,
  allowAgentDrop,
  allowRabbitMqPublish,
  allowRabbitMqConsume,
  onNameChange,
  onGroupChange,
  onReadOnlyChange,
  onAllowAgentInsertChange,
  onAllowAgentUpdateChange,
  onAllowAgentDeleteChange,
  onAllowAgentDdlChange,
  onAllowAgentDropChange,
  onAllowRabbitMqPublishChange,
  onAllowRabbitMqConsumeChange,
  showIndicesAsDataViews,
  onShowIndicesAsDataViewsChange,
  dataViews,
  onDataViewsChange,
  onEnvironmentChange,
  onProviderChange,
  onModeChange,
  onHostChange,
  onPortChange,
  onDatabaseChange,
  onUsernameChange,
  onPasswordChange,
  onFilePathChange,
  onConnStrChange,
  onAllowAgentMutationsChange,
  onRequireApprovalChange,
  onAllowRedisSetChange,
  onAllowRedisExpireChange,
  onAllowRedisDeleteChange,
  onBrowseFile,
  onTest,
  onSubmit,
  onCancel,
  loadDatabases,
  serverKey,
}: ConnectionFormProps) => {
  const [creatingGroup, setCreatingGroup] = useState(false)
  const [newGroup, setNewGroup] = useState("")

  const commitNewGroup = () => {
    const name = newGroup.trim()
    if (name) onGroupChange(name)
    setCreatingGroup(false)
    setNewGroup("")
  }

  return (
    <>
      <div className="mb-3 flex shrink-0 items-center justify-between">
        <p className="font-medium">{title}</p>
        <Button variant="ghost" size="sm" onClick={onCancel}>
          Close
        </Button>
      </div>

      <div className="min-h-0 flex-1 space-y-3 overflow-y-auto pr-1 pt-0.5">
        <Input placeholder="name" value={name} onChange={(e) => onNameChange(e.target.value)} />

        <ConnectionFormFields
          provider={provider}
          providerLocked={providerLocked}
          mode={mode}
          host={host}
          port={port}
          database={database}
          username={username}
          password={password}
          filePath={filePath}
          connStr={connStr}
          passwordKeepsStored={passwordKeepsStored}
          portInvalid={portInvalid}
          loadDatabases={loadDatabases}
          serverKey={serverKey}
          showRedisOperations={showMutationOptions}
          allowRedisSet={allowRedisSet}
          allowRabbitMqPublish={allowRabbitMqPublish}
          allowRabbitMqConsume={allowRabbitMqConsume}
          allowRedisExpire={allowRedisExpire}
          allowRedisDelete={allowRedisDelete}
          onAllowRedisSetChange={onAllowRedisSetChange}
          onAllowRabbitMqPublishChange={onAllowRabbitMqPublishChange}
          onAllowRabbitMqConsumeChange={onAllowRabbitMqConsumeChange}
          showIndicesAsDataViews={showIndicesAsDataViews}
          onShowIndicesAsDataViewsChange={onShowIndicesAsDataViewsChange}
          dataViews={dataViews}
          onDataViewsChange={onDataViewsChange}

          onAllowRedisExpireChange={onAllowRedisExpireChange}
          onAllowRedisDeleteChange={onAllowRedisDeleteChange}
          onProviderChange={onProviderChange}
          onModeChange={onModeChange}
          onHostChange={onHostChange}
          onPortChange={onPortChange}
          onDatabaseChange={onDatabaseChange}
          onUsernameChange={onUsernameChange}
          onPasswordChange={onPasswordChange}
          onFilePathChange={onFilePathChange}
          onConnStrChange={onConnStrChange}
          onBrowseFile={onBrowseFile}
        />

        <Select value={environment} onValueChange={(val) => { if (val) onEnvironmentChange(val) }}>
          <SelectTrigger className="w-full">
            <SelectValue placeholder="Environment" />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value="Development">Development</SelectItem>
            <SelectItem value="Staging">Staging</SelectItem>
            <SelectItem value="Production">Production</SelectItem>
          </SelectContent>
        </Select>

        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={readOnly} onChange={(e) => onReadOnlyChange(e.target.checked)} />
          Read-only database
        </label>

        {showMutationOptions && (showSqlPermissionOptions(provider) || showDocumentPermissionOptions(provider)) ? (
          <div className="flex flex-wrap gap-x-6 gap-y-1">
            <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={allowAgentInsert} onChange={(e) => onAllowAgentInsertChange?.(e.target.checked)} />
              Allow agent insert
            </label>
            <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={allowAgentUpdate} onChange={(e) => onAllowAgentUpdateChange?.(e.target.checked)} />
              Allow agent update
            </label>
            <label className="flex items-center gap-2 text-sm">
              <input type="checkbox" checked={allowAgentDelete} onChange={(e) => onAllowAgentDeleteChange?.(e.target.checked)} />
              Allow agent delete
            </label>
            {showSqlPermissionOptions(provider) ? (
              <>
                <label className="flex items-center gap-2 text-sm">
                  <input type="checkbox" checked={allowAgentDdl} onChange={(e) => onAllowAgentDdlChange?.(e.target.checked)} />
                  Allow agent create / alter
                </label>
                <label className="flex items-center gap-2 text-sm">
                  <input type="checkbox" checked={allowAgentDrop} onChange={(e) => onAllowAgentDropChange?.(e.target.checked)} />
                  Allow agent drop
                </label>
              </>
            ) : null}
          </div>
        ) : null}

        <Select
          value={creatingGroup ? NEW_GROUP : group || NO_GROUP}
          onValueChange={(value) => {
            if (!value) return
            if (value === NEW_GROUP) {
              setCreatingGroup(true)
              return
            }
            setCreatingGroup(false)
            onGroupChange(value === NO_GROUP ? "" : value)
          }}
        >
          <SelectTrigger className="w-full" aria-label="Connection group">
            <SelectValue placeholder="No group" />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value={NO_GROUP}>No group</SelectItem>
            {groupOptions.map((option) => (
              <SelectItem key={option} value={option}>
                {option}
              </SelectItem>
            ))}
            {group && !groupOptions.includes(group) ? (
              <SelectItem value={group}>{group}</SelectItem>
            ) : null}
            <SelectItem value={NEW_GROUP}>New group...</SelectItem>
          </SelectContent>
        </Select>

        {creatingGroup ? (
          <Input
            autoFocus
            placeholder="new group name"
            value={newGroup}
            aria-label="New group name"
            onChange={(e) => setNewGroup(e.target.value)}
            onBlur={commitNewGroup}
            onKeyDown={(e) => {
              if (e.key === "Enter") {
                e.preventDefault()
                commitNewGroup()
              }
              if (e.key === "Escape") {
                setCreatingGroup(false)
                setNewGroup("")
              }
            }}
          />
        ) : null}

        {showMutationOptions && showSqlPermissionOptions(provider) ? (
          <div className="flex flex-wrap gap-x-6 gap-y-1">
            <label className="flex items-center gap-2 text-sm">
              <input
                type="checkbox"
                checked={allowAgentMutations}

                onChange={(e) => onAllowAgentMutationsChange(e.target.checked)}
              />
              Allow agent mutations
            </label>
            <label className="flex items-center gap-2 text-sm">
              <input
                type="checkbox"
                checked={requireApprovalForMutations}
                onChange={(e) => onRequireApprovalChange(e.target.checked)}
              />
              Require approval for mutations
            </label>
          </div>
        ) : null}

        {testResult ? (
          <p className={`text-xs ${testResult.ok ? "text-green-600" : "text-destructive"}`}>
            {testResult.ok ? "OK" : "FAIL"} {testResult.message} ({testResult.latencyMs}ms)
          </p>
        ) : null}
      </div>

      <div className="mt-3 flex shrink-0 gap-2">
        <Button onClick={onSubmit} disabled={!ready}>
          Save
        </Button>
        <Button variant="outline" onClick={onTest} disabled={testing || !ready}>
          {testing ? "Testing…" : "Test"}
        </Button>
        <Button variant="outline" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </>
  )
}
