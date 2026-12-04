import type * as Monaco from "monaco-editor"
import { apiFetch } from "@/lib/api"
import type { SchemaInfo, TableSchema } from "../types"
import { aliasForTable } from "./alias"
import { stripLiterals } from "./sql-limit"

export interface CompletionContext {
  schema: SchemaInfo | null
  lastColumns: string[]
  /** Table name -> alias already used in the query. */
  aliases: Map<string, string>
  /** Needed to ask the server for suggestions; null falls back to local rules. */
  connectionId: string | null
  database: string | null
}

/** Mirrors the camelCase payload of Eling.Core.Database.SqlCompletionItem. */
interface ServerCompletionItem {
  label: string
  kind: string
  insertText: string
  detail?: string | null
  sortText?: string | null
}

const KEYWORDS = [
  "SELECT", "FROM", "WHERE", "JOIN", "INNER JOIN", "LEFT JOIN", "ON", "GROUP BY",
  "ORDER BY", "HAVING", "LIMIT", "INSERT", "UPDATE", "DELETE", "SET", "VALUES",
  "AND", "OR", "NOT", "NULL", "IS", "IN", "LIKE", "BETWEEN", "AS", "DISTINCT", "COUNT", "SUM",
]

const CONTEXT_KEYWORDS = ["FROM", "UPDATE", "INTO", "JOIN", "SELECT", "WHERE", "SET", "ON", "GROUP BY", "ORDER BY", "HAVING"]

/** Build a quoted identifier appropriate for the table name. */
const quote = (name: string): string => name.includes(" ") ? `\`${name}\`` : name

/** Monaco does not filter custom items itself; only offer what matches the token. */
const matches = (label: string, word: string): boolean =>
  word.length === 0 || label.toLowerCase().startsWith(word.toLowerCase())

/** Aliases used by tables other than the one being suggested. */
function otherAliases(aliases: Map<string, string>, table: string, word: string): string[] {
  const result: string[] = []
  for (const [name, alias] of aliases) {
    if (name === table) continue
    result.push(alias || aliasForTable(name, [...aliases.values()]))
  }
  // A table in the FROM clause that the regex map missed still gets an alias
  // derived from its name when the word before the cursor names it.
  if (word && !aliases.has(word)) result.push(aliasForTable(word, result))
  return result
}

type SuggestParts = {
  stripped: string
  dot: RegExpExecArray | null
  context: RegExpExecArray | null
  word: string
  range: Monaco.Range
}

/** Split the text before the cursor into the pieces both paths need. */
function partsFor(monaco: typeof Monaco, text: string, position: Monaco.Position): SuggestParts {
  const stripped = stripLiterals(text)
  const dot = /(?:^|[^a-z0-9_])([a-z0-9_]+)\.\s*([a-z0-9_]*)$/i.exec(stripped)
  const context = new RegExp(`(?:${CONTEXT_KEYWORDS.join("|")})\\s+([a-z0-9_]*)$`, "i").exec(stripped)
  const trailing = /([a-z0-9_]+)\s*$/i.exec(stripped)
  const word = dot ? dot[2] : (context?.[1] ?? trailing?.[1] ?? "")
  const range = new monaco.Range(position.lineNumber, position.column - word.length, position.lineNumber, position.column)
  return { stripped, dot, context, word, range }
}

/**
 * Local fallback. The server is the single source of truth for the alias/JOIN
 * rules; this path only runs when the endpoint is unreachable, so the editor
 * stays usable offline. Keep it behaviorally aligned with SqlCompletionService.
 */
function localSuggestions(
  monaco: typeof Monaco,
  parts: SuggestParts,
  ctx: CompletionContext,
): Monaco.languages.CompletionItem[] {
  const { stripped, dot, context, word, range } = parts
  const tables: TableSchema[] = ctx.schema?.tables ?? []
  const suggestions: Monaco.languages.CompletionItem[] = []

  if (dot) {
    const alias = dot[1].toLowerCase()
    const table = tables.find((t) => {
      const assigned = ctx.aliases.get(t.name) ?? aliasForTable(t.name, [...ctx.aliases.values()])
      return assigned.toLowerCase() === alias
    })
    const columns = table?.columns ?? (ctx.lastColumns.length > 0 ? ctx.lastColumns.map((name) => ({ name, dataType: "" })) : [])
    for (const column of columns) {
      if (!matches(column.name, dot[2])) continue
      suggestions.push({
        label: column.name,
        kind: monaco.languages.CompletionItemKind.Field,
        insertText: column.name,
        detail: column.dataType || undefined,
        range,
      })
    }
    return suggestions
  }

  const keyword = context ? context[0].trim().split(/\s+/)[0].toUpperCase() : ""

  if (keyword === "JOIN") {
    const usedTables = [...ctx.aliases.keys()].map((name) => name.toLowerCase())
    const related = new Set<string>()
    for (const table of tables) {
      for (const fk of table.foreignKeys ?? []) {
        if (usedTables.includes(fk.referencesTable.toLowerCase())) related.add(table.name)
      }
    }
    const ordered = tables.filter((t) => !usedTables.includes(t.name.toLowerCase()))
      .sort((a, b) => Number(related.has(b.name)) - Number(related.has(a.name)))
    for (const table of ordered) {
      if (!matches(table.name, word)) continue
      const alias = aliasForTable(table.name, otherAliases(ctx.aliases, table.name, word))
      const fk = (table.foreignKeys ?? []).find((key) => usedTables.includes(key.referencesTable.toLowerCase()))
      const leftAlias = fk ? ctx.aliases.get(fk.referencesTable) ?? aliasForTable(fk.referencesTable, []) : ctx.aliases.values().next().value ?? ""
      const insertText = fk
        ? `JOIN ${quote(table.name)} ${alias} ON ${leftAlias}.${fk.referencesColumn} = ${alias}.${fk.column}`
        : `JOIN ${quote(table.name)} ${alias} ON `
      suggestions.push({
        label: table.name,
        kind: monaco.languages.CompletionItemKind.Class,
        insertText,
        insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
        detail: related.has(table.name) ? "related by foreign key" : "table",
        sortText: related.has(table.name) ? "0" + table.name : "1" + table.name,
        range,
      })
    }
    return suggestions
  }

  const wantsTables = keyword === "FROM" || keyword === "UPDATE" || keyword === "INTO"
  if (wantsTables || (!keyword && word.length > 0)) {
    for (const table of tables) {
      if (!matches(table.name, word)) continue
      suggestions.push({
        label: table.name,
        kind: monaco.languages.CompletionItemKind.Class,
        insertText: quote(table.name),
        detail: "table",
        range,
      })
    }
  }
  if (!wantsTables) {
    const columns = tables.flatMap((table) => table.columns ?? [])
    const names = new Set([...columns.map((c) => c.name), ...ctx.lastColumns])
    for (const name of names) {
      if (!matches(name, word)) continue
      suggestions.push({
        label: name,
        kind: monaco.languages.CompletionItemKind.Field,
        insertText: name,
        range,
      })
    }
  }
  for (const keywordName of KEYWORDS) {
    if (!matches(keywordName, word)) continue
    suggestions.push({
      label: keywordName,
      kind: monaco.languages.CompletionItemKind.Keyword,
      insertText: keywordName,
      range,
    })
  }
  return suggestions
}

const kindFor = (monaco: typeof Monaco, kind: string): Monaco.languages.CompletionItemKind => {
  switch (kind) {
    case "Keyword": return monaco.languages.CompletionItemKind.Keyword
    case "Field": return monaco.languages.CompletionItemKind.Field
    case "Class": return monaco.languages.CompletionItemKind.Class
    default: return monaco.languages.CompletionItemKind.Text
  }
}

/**
 * Register the SQL completion provider once per editor host. Suggestions come
 * from the server so the same alias/JOIN rules can be reused by an agent; the
 * local rule set is a fallback for an unreachable endpoint.
 */
export function registerSqlCompletion(
  monaco: typeof Monaco,
  getContext: () => CompletionContext,
): Monaco.IDisposable {
  let controller: AbortController | null = null

  return monaco.languages.registerCompletionItemProvider("sql", {
    triggerCharacters: [".", " "],
    provideCompletionItems(model, position, _ctx, token) {
      const text = model.getValueInRange({
        startLineNumber: 1,
        startColumn: 1,
        endLineNumber: position.lineNumber,
        endColumn: position.column,
      })
      const parts = partsFor(monaco, text, position)
      const context = getContext()
      const local = () => localSuggestions(monaco, parts, context)

      // A superseded request must not overwrite a newer one.
      controller?.abort()
      if (!context.connectionId) return { suggestions: local() }

      const abort = new AbortController()
      controller = abort
      const subscription = token.onCancellationRequested(() => abort.abort())

      return apiFetch<ServerCompletionItem[]>(
        `/api/databases/${encodeURIComponent(context.connectionId)}/completions`,
        {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            sql: text,
            database: context.database ?? undefined,
            lastColumns: context.lastColumns,
          }),
          signal: abort.signal,
        },
      ).then((items) => ({
        suggestions: items.map((item) => ({
          label: item.label,
          kind: kindFor(monaco, item.kind),
          insertText: item.insertText,
          insertTextRules: item.kind === "Class"
            ? monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet
            : undefined,
          detail: item.detail ?? undefined,
          sortText: item.sortText ?? undefined,
          range: parts.range,
        })),
      })).catch(() => ({
        // An aborted request was superseded by a newer one; never answer with stale items.
        suggestions: abort.signal.aborted ? [] : local(),
      }))
        .finally(() => subscription.dispose())
    },
  })
}
