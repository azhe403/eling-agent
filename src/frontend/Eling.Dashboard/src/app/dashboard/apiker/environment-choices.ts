/** Module id -> environment name picked there; "" means an explicit Default pick. */
export type EnvironmentChoices = Record<string, string>

/** Parses the stored map; a corrupt value warns and yields an empty map. */
export function parseEnvironmentChoices(raw: string | null): EnvironmentChoices {
  if (raw === null) return {}
  let parsed: unknown
  try {
    parsed = JSON.parse(raw)
  } catch (error) {
    console.warn("Ignoring corrupt per-module environment choices", error)
    return {}
  }
  if (typeof parsed !== "object" || parsed === null || Array.isArray(parsed)) {
    console.warn("Ignoring per-module environment choices that are not an object")
    return {}
  }
  const choices: EnvironmentChoices = {}
  for (const [moduleId, name] of Object.entries(parsed)) {
    if (typeof name === "string") choices[moduleId] = name
    else console.warn(`Ignoring environment choice for module ${moduleId}: not a string`)
  }
  return choices
}

/** The module's own pick, or the last name chosen anywhere when it has none. */
export function chosenForModule(
  choices: EnvironmentChoices,
  lastChosen: string,
  moduleId: string | null,
): string {
  if (moduleId !== null && Object.hasOwn(choices, moduleId)) return choices[moduleId]
  return lastChosen
}

/** A new map with the module's pick set; the given map is not mutated. */
export function rememberChoice(
  choices: EnvironmentChoices,
  moduleId: string,
  name: string,
): EnvironmentChoices {
  return { ...choices, [moduleId]: name }
}
