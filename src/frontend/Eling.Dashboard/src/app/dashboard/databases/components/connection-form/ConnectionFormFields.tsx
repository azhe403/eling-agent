import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { Input } from "@/components/ui/input"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { DatabaseCombobox } from "@/app/dashboard/databases/DatabaseCombobox"
import { ConnMode, Provider } from "@/app/dashboard/databases/types"
import { showBrowseFile, showDatabaseField } from "@/app/dashboard/databases/utils/connection-helpers"


/**
 * The fields of a connection form, shared by the create and the edit dialog.
 *
 * The provider decides which fields apply: a SQLite connection names a file,
 * every other provider names a host and a port. The raw mode takes a
 * connection string instead of the individual fields.
 */
export interface ConnectionFormFieldsProps {
  /** The provider the form points at. The edit dialog cannot change it. */
  provider: Provider
  /** True when the provider cannot be changed (an existing connection). */
  providerLocked?: boolean
  mode: ConnMode
  host: string
  port: string
  database: string
  username: string
  password: string
  filePath: string
  connStr: string
  /** True when the password field keeps the stored password when left blank. */
  passwordKeepsStored?: boolean
  portInvalid: boolean
  /** The databases the server offers, loaded from the credentials typed. */
  loadDatabases: () => Promise<string[]>
  /** The key that names the server the credentials reach; a change reloads the list. */
  serverKey: string
  /** True when the per-operation Redis mutation checkboxes are shown. */
  showRedisOperations?: boolean
  allowRedisSet?: boolean
  allowRedisExpire?: boolean
  allowRedisDelete?: boolean
  onAllowRedisSetChange?: (value: boolean) => void
  onAllowRedisExpireChange?: (value: boolean) => void
  onAllowRedisDeleteChange?: (value: boolean) => void
  allowRabbitMqPublish?: boolean
  allowRabbitMqConsume?: boolean
  onAllowRabbitMqPublishChange?: (value: boolean) => void
  onAllowRabbitMqConsumeChange?: (value: boolean) => void
  onProviderChange: (value: string | null) => void
  onModeChange: (mode: ConnMode) => void
  onHostChange: (value: string) => void
  onPortChange: (value: string) => void
  onDatabaseChange: (value: string) => void
  onUsernameChange: (value: string) => void
  onPasswordChange: (value: string) => void
  onFilePathChange: (value: string) => void
  onConnStrChange: (value: string) => void
  onBrowseFile: () => void
}

export const ConnectionFormFields = ({
  provider,
  providerLocked,
  mode,
  host,
  port,
  database,
  username,
  password,
  filePath,
  connStr,
  passwordKeepsStored,
  portInvalid,
  loadDatabases,
  serverKey,
  showRedisOperations,
  allowRedisSet,
  allowRedisExpire,
  allowRedisDelete,
  onAllowRedisSetChange,
  onAllowRedisExpireChange,
  onAllowRedisDeleteChange,
  allowRabbitMqPublish,
  allowRabbitMqConsume,
  onAllowRabbitMqPublishChange,
  onAllowRabbitMqConsumeChange,
  onProviderChange,
  onModeChange,
  onHostChange,
  onPortChange,
  onDatabaseChange,
  onUsernameChange,
  onPasswordChange,
  onFilePathChange,
  onConnStrChange,
  onBrowseFile,
}: ConnectionFormFieldsProps) => {
  const providerSelect = (
    <Select value={provider} onValueChange={onProviderChange} disabled={providerLocked}>
      <SelectTrigger className="w-40">
        <SelectValue placeholder="Provider" />
      </SelectTrigger>
      <SelectContent>
        <SelectItem value="Sqlite">Sqlite</SelectItem>
        <SelectItem value="MySql">MySql</SelectItem>
        <SelectItem value="Redis">Redis</SelectItem>
        <SelectItem value="PostgreSql">PostgreSql</SelectItem>
        <SelectItem value="Elasticsearch">Elasticsearch</SelectItem>
        <SelectItem value="RabbitMq">RabbitMq</SelectItem>
      </SelectContent>
    </Select>
  )

  const modeToggle = (
    <div className="flex rounded-lg border p-0.5 w-fit">
      <Button size="sm" variant={mode === "manual" ? "secondary" : "ghost"} onClick={() => onModeChange("manual")}>
        Manual
      </Button>
      <Button size="sm" variant={mode === "raw" ? "secondary" : "ghost"} onClick={() => onModeChange("raw")}>
        Raw string
      </Button>
    </div>
  )

  /* Only a Redis connection has these operations, and only the edit form
     shows them (the create form registers a connection without mutations). */
  const redisOperations = showRedisOperations && provider === "Redis" ? (
    <div className="space-y-1 rounded-lg border p-2">
      <p className="text-xs font-medium text-muted-foreground">Redis operations</p>
      <div className="flex flex-wrap gap-x-6 gap-y-1">
        <label className="flex items-center gap-2 text-sm">
          <Checkbox
            checked={allowRedisSet ?? false}
            onCheckedChange={(checked) => onAllowRedisSetChange?.(checked === true)}
            aria-label="Allow set"
          />
          Allow set
        </label>
        <label className="flex items-center gap-2 text-sm">
          <Checkbox
            checked={allowRedisExpire ?? false}
            onCheckedChange={(checked) => onAllowRedisExpireChange?.(checked === true)}
            aria-label="Allow expire"
          />
          Allow expire
        </label>
        <label className="flex items-center gap-2 text-sm">
          <Checkbox
            checked={allowRedisDelete ?? false}
            onCheckedChange={(checked) => onAllowRedisDeleteChange?.(checked === true)}
            aria-label="Allow delete"
          />
          Allow delete
        </label>
      </div>
    </div>
  ) : null

  /* RabbitMQ publish is off by default; the checkbox is shown in both forms, and
     the backend refuses a publish unless it is on. */
  const rabbitOperations = provider === "RabbitMq" ? (
    <div className="space-y-1 rounded-lg border p-2">
      <p className="text-xs font-medium text-muted-foreground">RabbitMQ operations</p>
      <label className="flex items-center gap-2 text-sm">
        <Checkbox
          checked={allowRabbitMqPublish ?? false}
          onCheckedChange={(checked) => onAllowRabbitMqPublishChange?.(checked === true)}
          aria-label="Allow publish"
        />
        Allow publish (rmq_publish and the browser publish form)
      </label>
      <label className="flex items-center gap-2 text-sm">
        <Checkbox
          checked={allowRabbitMqConsume ?? false}
          onCheckedChange={(checked) => onAllowRabbitMqConsumeChange?.(checked === true)}
          aria-label="Allow consume"
        />
        Allow consume (rmq_consume removes messages for good; separate from publish)
      </label>

    </div>
  ) : null

  if (mode === "raw") {
    return (

      <div className="space-y-3">
        {providerLocked ? null : (
          <div className="flex flex-wrap items-center gap-2">
            {providerSelect}
            {modeToggle}
          </div>
        )}
        <div className="flex gap-2">
          <Input
            placeholder={provider === "Sqlite" ? "Data Source path or connection string" : "connection string"}
            value={connStr}
            onChange={(e) => onConnStrChange(e.target.value)}
            className="flex-1"
          />
          {showBrowseFile(provider) ? (
            <Button type="button" variant="outline" onClick={onBrowseFile}>
              Browse
            </Button>
          ) : null}
        </div>
        {redisOperations}
        {rabbitOperations}
      </div>
    )
  }

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center gap-2">
        {providerLocked ? <Input value={provider} disabled className="w-32" /> : providerSelect}
        {modeToggle}
      </div>

      {provider === "Elasticsearch" ? (
        /* An Elasticsearch cluster has no database or file path: the fields
           it names are the endpoint and the account. TLS: only raw mode
           speaks https today. */
        <div className="space-y-2">
          <div className="grid gap-2 sm:grid-cols-2">
            <Input placeholder="host" value={host} onChange={(e) => onHostChange(e.target.value)} />
            <Input placeholder="port" value={port} onChange={(e) => onPortChange(e.target.value)} aria-invalid={portInvalid} />
            <Input placeholder="username" value={username} onChange={(e) => onUsernameChange(e.target.value)} />
            <Input
              type="password"
              placeholder={passwordKeepsStored ? "password (leave empty to keep the stored one)" : "password"}
              value={password}
              onChange={(e) => onPasswordChange(e.target.value)}
            />
          </div>
          <p className="text-xs text-muted-foreground">
            No TLS in manual mode — use raw connection string mode for `https://`.
          </p>
        </div>
      ) : provider === "Sqlite" ? (
        <div className="flex gap-2">
          <Input
            placeholder="database file"
            value={filePath}
            onChange={(e) => onFilePathChange(e.target.value)}
            className="flex-1"
          />
          <Button type="button" variant="outline" onClick={onBrowseFile}>
            Browse
          </Button>
        </div>
      ) : (
        <div className="grid gap-2 sm:grid-cols-2">
          <Input placeholder="host" value={host} onChange={(e) => onHostChange(e.target.value)} />
          <Input
            placeholder={provider === "MySql" ? "port (3306)" : provider === "PostgreSql" ? "port (5432)" : provider === "RabbitMq" ? "port (15672, management API)" : "port"}

            value={port}
            onChange={(e) => onPortChange(e.target.value)}
            aria-invalid={portInvalid}
          />
          <Input placeholder="username" value={username} onChange={(e) => onUsernameChange(e.target.value)} />
          <Input
            type="password"
            placeholder={passwordKeepsStored ? "password (leave empty to keep the stored one)" : "password"}
            value={password}
            onChange={(e) => onPasswordChange(e.target.value)}
          />
          {/* Last, because the list it offers comes from the server these
              credentials reach. */}
          {showDatabaseField(provider) ? (
          <DatabaseCombobox
            value={database}
            onChange={onDatabaseChange}
            loadDatabases={loadDatabases}
            serverKey={serverKey}
            placeholder="database (optional - pick or type)"
            className="sm:col-span-2"
          />
          ) : null}

        </div>
      )}

      {redisOperations}
      {rabbitOperations}

      {portInvalid ? <p className="text-xs text-destructive">Port must be a number between 1 and 65535.</p> : null}
    </div>
  )
}
