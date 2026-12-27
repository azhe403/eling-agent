#!/bin/sh
# Removes stale build output folders (repo-root .bin-* folders). Run by
# .husky/post-commit; safe to run by hand.
#
# Usage: sh scripts/clean-bin.sh [ROOT]
#   ROOT defaults to the repository that contains this script. Tests pass a
#   scratch directory here so the real repo root is never touched.
#
# Never removed: .bin (dev build and manual runs), .bin-dev-* (the slots
# scripts/DevRelay.cs runs the dev backend from), .bin-relay* (DevRelay itself).
#
# A candidate is kept, not removed, when:
#   - a file in it was written in the last 15 minutes;
#   - a live process uses it: on Linux and Git for Windows through /proc (cwd,
#     executable, open files, command-line arguments); on macOS through lsof
#     and ps. Where no such check exists, or lsof/ps are missing, it is kept;
#   - it cannot be renamed. This is the check for native Windows processes,
#     which /proc cannot see: Windows refuses to rename a folder that is in use.
#
# Deletion never touches the original path directly. The folder is first
# renamed to .bin-trash-<pid>-<n>, which is atomic and only succeeds when
# nothing holds it open; the trash copy is then deleted. If that deletion is
# interrupted, the trash folder stays and the next run removes it, unless the
# run that created it is still alive.
#
# Only prints. Always exits 0, so cleanup can never fail a commit.

ROOT="${1:-}"
if [ -z "$ROOT" ]; then
  ROOT="$(cd "$(dirname "$0")/.." 2>/dev/null && pwd)" || exit 0
fi
cd "$ROOT" 2>/dev/null || exit 0
ROOT="$(pwd)"

IDLE_MINUTES=15
TRASH_PREFIX=.bin-trash-
seq=0

case "$(uname -s 2>/dev/null)" in
  Darwin*) PLATFORM=mac ;;
  *) PLATFORM=other ;;
esac

HAVE_PROC=0
if [ -d /proc/self ]; then
  HAVE_PROC=1
fi

# Linux and Git for Windows: succeeds when a live process uses the absolute
# folder path $1 as cwd, executable, open file (symlinks under /proc/<pid>) or
# command-line text. The pattern reaches grep on stdin, not in argv, so grep's
# own command line can never match.
proc_in_use() {
  if [ -n "$(find /proc -mindepth 2 -maxdepth 3 -type l \
      \( -lname "$1" -o -lname "$1/*" \) -print -quit 2>/dev/null)" ]; then
    return 0
  fi
  if [ -n "$(printf '%s\n' "$1" | grep -aFl -f - /proc/[0-9]*/cmdline 2>/dev/null)" ]; then
    return 0
  fi
  return 1
}

# macOS: lsof lists processes with the folder open or as cwd; ps command lines
# catch the rest. The path goes through the environment, not argv, so awk's
# own command line cannot match. Returns 2 when lsof or ps is missing.
mac_in_use() {
  command -v lsof >/dev/null 2>&1 || return 2
  command -v ps >/dev/null 2>&1 || return 2
  if [ -n "$(lsof -t +D "$1" 2>/dev/null)" ]; then
    return 0
  fi
  if ps -axww -o command= 2>/dev/null \
      | CB_PATH="$1" awk 'index($0, ENVIRON["CB_PATH"]) { found = 1 } END { exit !found }'; then
    return 0
  fi
  return 1
}

# Returns 0 when the folder is busy or cannot be checked here, 1 when it is
# safe to try the rename.
busy_or_unknown() {
  if [ "$HAVE_PROC" = 1 ]; then
    if proc_in_use "$1"; then
      return 0
    fi
  fi
  if [ "$PLATFORM" = mac ]; then
    mac_in_use "$1"
    case $? in
      1) return 1 ;;
      *) return 0 ;;
    esac
  fi
  if [ "$HAVE_PROC" = 1 ]; then
    return 1
  fi
  return 0
}

# Moves folder $1 (display name $2) to a unique trash name, then deletes it.
# $3 is 1 to apply the 15-minute write check, 0 for trash leftovers.
remove_folder() {
  d="$1"
  name="$2"
  if [ "$3" = 1 ] && [ -n "$(find "$d" -mmin -"$IDLE_MINUTES" 2>/dev/null | head -n 1)" ]; then
    echo "clean-bin: kept $name (written in the last $IDLE_MINUTES minutes)"
    return
  fi
  if busy_or_unknown "$d"; then
    echo "clean-bin: kept $name (in use by a running process, or no reliable check here)"
    return
  fi

  seq=$((seq + 1))
  trash="$ROOT/$TRASH_PREFIX$$-$seq"
  if [ -e "$trash" ] || ! mv -- "$d" "$trash" 2>/dev/null; then
    echo "clean-bin: kept $name (could not rename it: still in use?)"
    return
  fi

  size="$(du -sk "$trash" 2>/dev/null | cut -f1)"
  if rm -rf -- "$trash" 2>/dev/null && [ ! -e "$trash" ]; then
    echo "clean-bin: removed $name (${size:-?} KB)"
  else
    echo "clean-bin: removed $name from the build roots, but deletion was incomplete; ${trash##*/} will be retried next run"
  fi
}

seen=0
for d in "$ROOT"/.bin-*; do
  [ -d "$d" ] || continue
  [ -L "$d" ] && continue
  name="${d##*/}"
  case "$name" in
    .bin-dev-*|.bin-relay*|"$TRASH_PREFIX"*) continue ;;
  esac
  seen=1
  remove_folder "$d" "$name" 1
done

for d in "$ROOT/$TRASH_PREFIX"*; do
  [ -d "$d" ] || continue
  [ -L "$d" ] && continue
  name="${d##*/}"
  owner="${name#"$TRASH_PREFIX"}"
  owner="${owner%%-*}"
  if [ -n "$owner" ] && kill -0 "$owner" 2>/dev/null; then
    continue
  fi
  seen=1
  remove_folder "$d" "$name" 0
done

if [ "$seen" = 0 ]; then
  echo "clean-bin: no stale .bin-* folders"
fi
exit 0
