/** True only when the build sets NEXT_PUBLIC_ELING_DEMO=1. */
export const DEMO_MODE = process.env.NEXT_PUBLIC_ELING_DEMO === "1"

/** The one sentence every refused write says. */
export const DEMO_WRITE_NOTE =
  "Demo mode: changes are not saved. Run Eling on your own machine to make changes."
