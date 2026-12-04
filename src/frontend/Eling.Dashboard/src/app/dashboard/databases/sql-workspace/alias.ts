/** Alias generation for tables in a SQL query. */

const VOWELS = new Set(["a", "e", "i", "o", "u"]);

const isConsonant = (ch: string): boolean => /[a-z]/i.test(ch) && !VOWELS.has(ch.toLowerCase());

/**
 * Build the base alias from the table name:
 * - the leading underscore segment contributes its first character only;
 * - later segments of at most three characters stay whole, longer ones
 *   contribute their first character.
 * A one-character result becomes the first two plus the last two letters of
 * the name. Two-character results are kept as-is, like `mst_route` -> `mr`.
 */
export function baseAliasForTable(name: string): string {
  const segments = name.split("_").filter(Boolean);
  if (segments.length === 0) return "";

  if (segments.length === 1) {
    const segment = segments[0];
    if (segment.length <= 3) return segment;
    const rest = segment.slice(1).split("").filter(isConsonant).slice(0, 3);
    return segment[0] + rest.join("");
  }

  const pieces = [
    segments[0].slice(0, 1),
    ...segments.slice(1).map((segment) => (segment.length <= 3 ? segment : segment.slice(0, 1))),
  ];
  const joined = pieces.join("");

  if (joined.length === 1) {
    return name.slice(0, 2) + name.slice(-2);
  }
  return joined;
}

/** Extend a colliding alias with unused consonants of the table name. */
function extendAlias(base: string, name: string): string {
  const consonants = name.split("").filter(isConsonant);
  const fromBack = [...consonants].reverse();
  const candidates = [...fromBack, ...consonants];
  let alias = base;
  for (const ch of candidates) {
    if (alias.toLowerCase().includes(ch.toLowerCase())) continue;
    alias += ch;
    break;
  }
  return alias;
}

/** Generate an alias that does not collide with the aliases already in use. */
export function aliasForTable(name: string, used: readonly string[]): string {
  const occupied = new Set(used.map((value) => value.toLowerCase()));
  let alias = baseAliasForTable(name) || "t";
  while (occupied.has(alias.toLowerCase())) {
    const extended = extendAlias(alias, name);
    if (extended === alias) break;
    alias = extended;
  }
  return alias;
}
