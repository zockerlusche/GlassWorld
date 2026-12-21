#!/usr/bin/env bash
# A1525 (L821): the headless import of the Godot project, once more if it crashes. Godot sometimes dies with a segfault
# while it imports; the scripts swallowed that (`--import ... || true`) and the run after it then failed with a misleading
# error. Here the import runs with the same switches as before, a crash is reported (exit code, the end of its log) and
# the import is tried exactly once more; a second crash stops the caller. An ordinary import error (exit code 1) and a
# timeout go on as before: the run after the import reports what is wrong.
#
# Usage (sourced): source tools/ci/godot-import.sh; godot_import "$GODOT" "$GAME" || exit 1

# How long one import may take, in seconds (GWTL #53430: 600).
GODOT_IMPORT_TIMEOUT_S="${GODOT_IMPORT_TIMEOUT_S:-600}"
# How often the import is tried when it crashes (the first try and one more).
GODOT_IMPORT_TRIES=2

# Whether an import with exit code $1 and log file $2 crashed: killed by a signal (128 + n, not the timeout's 124), or
# Godot's crash handler wrote its line ("Program crashed with signal 11" on Linux, "CrashHandlerException: Program
# crashed" on Windows).
godot_import_crashed() {
  local code="$1" log="$2"
  { [[ "$code" -ge 128 && "$code" -ne 124 ]]; } || grep -q "Program crashed" "$log"
}

godot_import() {
  local godot="$1" game="$2" log code try
  log="$(mktemp)"
  for ((try = 1; try <= GODOT_IMPORT_TRIES; try++)); do
    code=0
    timeout "$GODOT_IMPORT_TIMEOUT_S" "$godot" --headless --path "$game" --import >"$log" 2>&1 || code=$?
    if ! godot_import_crashed "$code" "$log"; then
      rm -f "$log"
      return 0
    fi
    echo "GODOT_IMPORT_CRASH code=$code try=$try" >&2
    tail -n 20 "$log" >&2
  done
  rm -f "$log"
  echo "GODOT_IMPORT_FAIL: the Godot import crashed $GODOT_IMPORT_TRIES times" >&2
  return 1
}
