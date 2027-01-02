namespace Eling.Backend.Tools;

/// <summary>
/// Static catalog of every MCP tool Eling exposes, grouped for the dashboard
/// and for group-based policy toggles. Descriptions stay short: the full
/// contracts live on the <c>[McpServerTool]</c> attributes.
/// </summary>
public static class ToolCatalog
{
    public const string MemoryGroup = "memory";
    public const string CodebaseGroup = "codebase";
    public const string FilesystemGroup = "filesystem";
    public const string DiagnosticsGroup = "diagnostics";
    public const string DatabaseGroup = "database";
    public const string SkillsGroup = "skills";
    public const string DocsGroup = "docs";
    public const string ApikerGroup = "apiker";
    public const string ElingGroup = "eling";

    public static readonly IReadOnlyList<ToolDefinition> All = new List<ToolDefinition>
    {
        new("recall", MemoryGroup, "Recall relevant workspace context for the current task (memories, codebase status, project scope, about block with version info)."),
        new("memory_save", MemoryGroup, "Save a durable memory to the knowledge store."),
        new("memory_get", MemoryGroup, "Retrieve a memory by its ID."),
        new("memory_list", MemoryGroup, "List memories, optionally filtered by status."),
        new("memory_search", MemoryGroup, "Search memories by keyword query."),
        new("memory_delete", MemoryGroup, "Delete a memory by its ID."),
        new("memory_set_status", MemoryGroup, "Change only the status of memories (active, superseded, archived)."),
        new("memory_rebuild_index", MemoryGroup, "Rebuild the search index from all stored memories."),
        new("memory_maintenance", MemoryGroup, "Run on-demand memory maintenance (dedup, merge, cleanup)."),
        new("memory_init_project", MemoryGroup, "Create a project .eling directory after user consent."),
        new("memory_project_status", MemoryGroup, "Report the project-scope posture of the working directory."),
        new("memory_project_scope_policy", MemoryGroup, "Set a machine-local project-scope policy decision."),
        new("memory_copy_to_project", MemoryGroup, "Copy a memory to the current project scope."),
        new("memory_promote_to_global", MemoryGroup, "Promote a project memory to global scope."),
        new("tools_policy", MemoryGroup, "Inspect or modify the enabled state of MCP tools in real time."),
        new("codebase_search", CodebaseGroup, "Search the codebase index and return path, lines, and snippet."),
        new("codebase_index", CodebaseGroup, "Build or refresh the codebase search index."),
        new("workspace_root", FilesystemGroup, "Return the absolute sandbox root of this server."),
        new("path_test", FilesystemGroup, "Check whether a path exists and report its kind and size."),
        new("directory_create", FilesystemGroup, "Create a directory under the project root."),
        new("directory_list", FilesystemGroup, "List the contents of a directory."),
        new("glob", FilesystemGroup, "Find files and directories matching a glob pattern."),
        new("file_read", FilesystemGroup, "Read a text file under the project root."),
        new("file_read_any", FilesystemGroup, "Read any file on disk with no sandbox restriction."),
        new("file_write", FilesystemGroup, "Write a UTF-8 text file under the project root (preferred for new files; overwrite only if truly necessary)."),
        new("file_delete", FilesystemGroup, "Permanently delete a file under the project root."),
        new("directory_delete", FilesystemGroup, "Permanently delete a directory under the project root."),
        new("file_move", FilesystemGroup, "Move or rename a file under the project root."),
        new("directory_move", FilesystemGroup, "Move or rename a directory under the project root."),
        new("file_copy", FilesystemGroup, "Copy a file under the project root."),
        new("directory_copy", FilesystemGroup, "Copy a directory tree under the project root."),
        new("file_edit", FilesystemGroup, "Surgically replace text in a file under the project root."),
        new("file_append", FilesystemGroup, "Append text to the end of a file under the project root."),
        new("file_search", FilesystemGroup, "Search file contents under a base path."),
        new("log_list", DiagnosticsGroup, "List available Eling log files (active + rotated archives)."),
        new("log_read", DiagnosticsGroup, "Read recent entries from an Eling log file for diagnosis."),
        new("shell", DiagnosticsGroup, "Run a shell command in the foreground or, with background=true, as a detached job. Disabled by default."),
        new("shell_execute", DiagnosticsGroup, "Deprecated alias of shell (foreground). Run a shell command through the platform shell with a configurable sandbox, timeout and output cap. Disabled by default."),
        new("shell_job_start", DiagnosticsGroup, "Deprecated alias of shell (background=true). Start a long-running detached shell job and return its job id and pid."),
        new("shell_job_list", DiagnosticsGroup, "List background shell jobs with status, pid and timestamps."),
        new("shell_job_log", DiagnosticsGroup, "Read, search or follow a background shell job's log."),
        new("shell_job_wait", DiagnosticsGroup, "Wait for a background shell job to finish and return its status and log tail."),
        new("shell_job_stop", DiagnosticsGroup, "Stop a background shell job by terminating its process tree."),
        new("shell_job_set_policy", DiagnosticsGroup, "Change a background shell job's restart policy (Off, Always, UnlessStopped, OnFailure)."),
        new("port_wait", DiagnosticsGroup, "Wait until local ports accept connections (mode all/any, bounded by timeout; optional HTTP health check)."),
        new("commit_lease", DiagnosticsGroup, "Take the commit lease for this checkout, folding the preflight conflict check into the claim."),
        new("commit_release", DiagnosticsGroup, "Release this session's commit leases once the commit lands (or is abandoned)."),
        new("commit_list_active", DiagnosticsGroup, "List the live commit leases on this checkout, optionally filtered by branch."),
        new("commit_wait", DiagnosticsGroup, "Wait server-side until no other session holds a live commit lease on this checkout and branch."),
        new("db_list_connections", DatabaseGroup, "List registered database connections and any unimported ones found in the workspace."),
        new("db_detect_connections", DatabaseGroup, "Preview database connection strings found in the workspace appsettings*.json files."),
        new("db_import_connections", DatabaseGroup, "Import approved connection strings into the registry as read-only connections."),
        new("db_get_schema", DatabaseGroup, "Get schema (tables, columns, foreign keys, indexes) for a registered database connection."),
        new("db_query", DatabaseGroup, "Run a read-only SQL query (SELECT, EXPLAIN, PRAGMA, SHOW, DESCRIBE/DESC, and WITH CTEs) against a registered database connection."),
        new("db_insert", DatabaseGroup, "Insert rows with one approved INSERT statement (bounded transaction)."),
        new("db_update", DatabaseGroup, "Update rows with one approved UPDATE statement (bounded transaction)."),
        new("db_delete", DatabaseGroup, "Delete rows with one person-approved DELETE statement (bounded transaction)."),
        new("db_ddl", DatabaseGroup, "Run one approved DDL statement (CREATE/ALTER/DROP table, view or index)."),
        new("redis_scan", DatabaseGroup, "Browse a Redis connection as a lazy key tree, one page at a time."),
        new("redis_inspect", DatabaseGroup, "Inspect a single Redis key: type, TTL, length, encoding, and a capped value preview."),
        new("redis_set", DatabaseGroup, "Set one Redis string key, optionally with a TTL (needs approval or an auto-allow window)."),
        new("redis_expire", DatabaseGroup, "Set or remove one Redis key's expiry (needs approval or an auto-allow window)."),
        new("redis_delete", DatabaseGroup, "Delete one exact Redis key (needs approval or an auto-allow window)."),
        new("es_indices", DatabaseGroup, "List the indices on the Elasticsearch cluster (read-only): names, health, status, doc counts and shard stats."),
        new("es_mapping", DatabaseGroup, "Get the raw mappings and settings of an Elasticsearch index (read-only)."),
        new("es_search", DatabaseGroup, "Run a raw _search on an Elasticsearch index (read-only): optional query/sort/aggregations, up to 50 rows, from+size capped at 10,000."),
        new("es_count", DatabaseGroup, "Count documents matching a raw _search query clause on an Elasticsearch index (read-only)."),
        new("rmq_list", DatabaseGroup, "List RabbitMQ vhosts, or the queues or exchanges of one vhost (read-only)."),
        new("rmq_inspect", DatabaseGroup, "Inspect one RabbitMQ queue: message counts, consumers, arguments and bindings (read-only)."),
        new("rmq_peek", DatabaseGroup, "Read RabbitMQ queue messages; always requeued, so they become redelivered (bounded count and payload size)."),
        new("rmq_consume", DatabaseGroup, "Remove up to 10 messages from a RabbitMQ queue (needs the connection consume permission); the messages are gone and no consumer of that queue receives them."),
        new("rmq_publish", DatabaseGroup, "Publish one JSON message to a RabbitMQ queue or exchange (needs the connection publish permission)."),
        new("mongo_list", DatabaseGroup, "List the databases of a MongoDB connection, or the collections of one database (read-only)."),
        new("mongo_inspect", DatabaseGroup, "Inspect one MongoDB collection: estimated counts and sizes, indexes, and the fields seen in a random sample (read-only)."),
        new("mongo_find", DatabaseGroup, "Find documents in a MongoDB collection with filter, projection and sort; up to 100 per page (read-only)."),
        new("mongo_count", DatabaseGroup, "Count the documents of a MongoDB collection that match a filter (read-only)."),
        new("mongo_aggregate", DatabaseGroup, "Run an aggregation pipeline on a MongoDB collection; stages that write and server-side JavaScript are refused (read-only)."),
        new("mongo_insert", DatabaseGroup, "Insert up to 100 documents into a MongoDB collection (needs the connection insert permission and approval)."),
        new("mongo_update", DatabaseGroup, "Update the MongoDB documents a filter matches with update operators, within a document limit (needs the connection update permission and approval)."),
        new("mongo_delete", DatabaseGroup, "Delete the MongoDB documents a filter matches, within a document limit (needs the connection delete permission and approval)."),
        new("skill_save", SkillsGroup, "Save a skill to the global catalog (create or update by name)."),
        new("skill_get", SkillsGroup, "Retrieve a skill by its ULID or name."),
        new("skill_search", SkillsGroup, "Search skills by keyword across both origins (Eling-managed and external)."),
        new("skill_list", SkillsGroup, "List the skill catalog, paginated, with tag/origin filters."),
        new("skill_delete", SkillsGroup, "Move a skill to the catalog trash (works for external skills too; restorable)."),
        new("skill_restore", SkillsGroup, "Restore a trashed skill back into the active catalog."),
        new("skill_adopt", SkillsGroup, "Adopt an externally-supplied skill in place, making it Eling-managed (explicit, permanent)."),
        new("skill_store_sync", SkillsGroup, "Fetch the configured skill-store repositories and rescan the skill index."),
        new("skill_install", SkillsGroup, "Install a skill from the skill store into the catalog as an external skill (never adopted)."),
        new("doc_search", DocsGroup, "Search documents using FTS5 with filters for workspace, kind, topic, pathPrefix."),
        new("doc_read", DocsGroup, "Read a document by ID with modes: full, section, map."),
        new("doc_list", DocsGroup, "List documents grouped by topic with filters."),
        new("doc_staleness", DocsGroup, "Generate staleness report for unresolved refs, superseded docs, stale drafts, untouched docs."),
        new("doc_audit", DocsGroup, "Get audit entries for a document or scope."),
        new("doc_relation", DocsGroup, "Read spec↔plan relations (Implements, Supersedes, References)."),
        new("doc_save", DocsGroup, "Create or update a Markdown doc at a workspace root; metadata is stored in the global SQLite docs index."),
        new("doc_annotate", DocsGroup, "Annotate a section of a doc; stored in the global SQLite docs index."),
        new("doc_index", DocsGroup, "Incremental rescan of one workspace or all registered workspaces."),
        new("doc_scope_policy", DocsGroup, "Inspect or change the workspace's docs coverage policy."),
        new("apiker_modules", ApikerGroup, "List Apiker module ids and names as a tree (no contents)."),
        new("apiker_requests", ApikerGroup, "List request ids and names in a module or the Scratchpad."),
        new("apiker_environments", ApikerGroup, "List environment ids and names per module (no base URLs or headers)."),
        new("apiker_specs", ApikerGroup, "List imported spec ids, names and schedule status (no values)."),
        new("apiker_run", ApikerGroup, "Execute a named Apiker item with optional body, query, variables or a preset."),
        new("apiker_import_curl", ApikerGroup, "Parse a curl command and save it in the Scratchpad."),
        new("apiker_presets", ApikerGroup, "List Apiker preset ids, request ids and names (no inputs)."),
        new("apiker_save_preset", ApikerGroup, "Create or update a named preset for a request's inputs."),
        new("apiker_delete_preset", ApikerGroup, "Delete an Apiker preset by id."),
        new("self_update", ElingGroup, "Apply the newest Eling backend release in place (restart is a separate, opt-in step; the desktop app is not updated; later=true records a Later choice for today without downloading)."),
    }.AsReadOnly();

    public static bool Exists(string toolName)
        => All.Any(tool => string.Equals(tool.Name, toolName, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<string> MembersOf(string group)
        => All
            .Where(tool => string.Equals(tool.Group, group, StringComparison.OrdinalIgnoreCase))
            .Select(tool => tool.Name)
            .ToList()
            .AsReadOnly();
}
