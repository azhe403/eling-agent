/** Remove string literals and comments so keyword checks never match inside them. */

export function stripLiterals(sql: string): string {
  return sql
    .replace(/--[^\n]*/g, " ")
    .replace(/\/\*[\s\S]*?\*\//g, " ")
    .replace(/'(?:''|[^'])*'/g, "''")
    .replace(/"(?:(""|[^"])*)"/g, '""')
    .replace(/`(?:``|[^`])*`/g, "``");
}

/** Append the dropdown limit to a boundless read statement. */
export function withAutoLimit(sql: string, limit: number): string {
  const stripped = stripLiterals(sql);
  if (!/^\s*(select|with)\b/i.test(stripped)) return sql;
  if (/\blimit\b/i.test(stripped)) return sql;
  const trimmed = sql.trim().replace(/;?\s*$/, "");
  return `${trimmed} LIMIT ${limit}`;
}
