#!/usr/bin/env bash
# Exports the Windows release build and checks that it starts headless with the core (B0 acceptance).
# Usage: GODOT=/path/to/Godot_v4.7.2-stable_mono_win64_console.exe bash tools/export-windows.sh [OUT_DIR]
# Needs the Godot 4.7.2 .NET export templates. The data folder content/ is copied next to the
# executable (ContentLocator looks there in exported builds).
# EXPORT_WORLD=island|placeholder (optional) writes GLASSWORLD_WORLD into the start scripts, so the test
# package starts new worlds as the generated island or as the placeholder whatever
# content/look/world.json says (TL #19505); without it the data value applies.
set -euo pipefail
# Windows paths for Godot under Git Bash (pwd -W), plain pwd elsewhere.
ROOT="$(cd "$(dirname "$0")/.." && (pwd -W 2>/dev/null || pwd))"
GAME="$ROOT/game"
OUT="${1:-$GAME/export}"
: "${GODOT:?environment variable GODOT is not set}"
WORLD="${EXPORT_WORLD:-}"
if [[ -n "$WORLD" && "$WORLD" != "island" && "$WORLD" != "placeholder" ]]; then
  echo "EXPORT_FAIL: EXPORT_WORLD must be 'island' or 'placeholder', not '$WORLD'" >&2
  exit 2
fi

PRESETS="$GAME/export_presets.cfg"
if [ ! -f "$PRESETS" ]; then
  # export_presets.cfg is machine-local (.gitignore); the Windows preset has no secrets.
  cat >"$PRESETS" <<'CFG'
[preset.0]

name="Windows Desktop"
platform="Windows Desktop"
runnable=true
dedicated_server=false
custom_features=""
export_filter="all_resources"
include_filter=""
exclude_filter=""
export_path="export/GlassWorld.exe"
encryption_include_filters=""
encryption_exclude_filters=""
encrypt_pck=false
encrypt_directory=false

[preset.0.options]

binary_format/embed_pck=false
binary_format/architecture="x86_64"
codesign/enable=false
application/modify_resources=false
dotnet/include_scripts_content=false
dotnet/include_debug_symbols=false
dotnet/embed_build_outputs=false
CFG
fi

mkdir -p "$OUT"
# Never delete the repository's own data: the output must not be the repository or contain content/.
OUT_REAL="$(cd "$OUT" && (pwd -W 2>/dev/null || pwd))"
case "$OUT_REAL/" in
  "$ROOT/"|"$ROOT/content/"*)
    echo "EXPORT_FAIL: output folder '$OUT' is the repository or inside content/" >&2
    exit 1
    ;;
esac
if [ -e "$OUT/content" ] && [ ! -f "$OUT/GlassWorld.exe" ]; then
  echo "EXPORT_FAIL: '$OUT/content' exists but is not from an earlier export (no GlassWorld.exe next to it)" >&2
  exit 1
fi
# The import, once more if it crashes (A1525); a second crash stops the export.
# shellcheck source=ci/godot-import.sh
source "$ROOT/tools/ci/godot-import.sh"
godot_import "$GODOT" "$GAME" || { echo "EXPORT_FAIL: the Godot import crashed twice" >&2; exit 1; }
EXPORT_LOG="$(mktemp)"
if ! "$GODOT" --headless --path "$GAME" --export-release "Windows Desktop" "$OUT/GlassWorld.exe" >"$EXPORT_LOG" 2>&1; then
  tail -20 "$EXPORT_LOG" >&2
  echo "EXPORT_FAIL: Godot export failed" >&2
  exit 1
fi
rm -rf "$OUT/content"
cp -r "$ROOT/content" "$OUT/content"
# Build id beside the executable: the commit, marked when the working tree differs from it. The benchmark
# prints it (BENCH_ENV build=…), so a measurement names the build it ran on.
BUILD="$(git -C "$ROOT" rev-parse --short=12 HEAD 2>/dev/null || echo unknown)"
if [[ -n "$(git -C "$ROOT" status --porcelain 2>/dev/null)" ]]; then
  BUILD="$BUILD-dirty"
fi
printf '%s\n' "$BUILD" > "$OUT/build.txt"

LOG="$(mktemp)"
GLASSWORLD_WORLD="$WORLD" timeout 120 "$OUT/GlassWorld.exe" --headless -- --smoke-frames=120 >"$LOG" 2>&1 || true
if ! grep -Eq '^WORLD_OK seed=[0-9]+ inhabitants=[1-9][0-9]* ' "$LOG" || ! grep -Eq '^SMOKE_OK frames=[0-9]+$' "$LOG" || grep -Eq '^(ERROR|SCRIPT ERROR)|Unhandled exception' "$LOG"; then
  cat "$LOG" >&2
  echo "EXPORT_FAIL: exported build did not start the core world" >&2
  exit 1
fi
grep -E '^WORLD_OK' "$LOG"
# The exported build must reach the island scene's benchmark (B2-7): the templates take no scene path,
# so this is the only proof that the measurement can run on an export. Headless, one second, no window.
BENCH_DIR="$(mktemp -d)"
# The first pass of the benchmark data, whatever it is called (review GW3 #234).
if ! BENCH_HEADLESS=1 BENCH_PASS_LIMIT=1 BENCH_TIMEOUT_S=180 bash "$ROOT/tools/benchmark.sh" "$OUT/GlassWorld.exe" 1280x720 "$BENCH_DIR" --bench-seconds=1 --bench-warmup=0.5 >"$BENCH_DIR/out.log" 2>&1 \
  || ! grep -Eq '^BENCH_DONE ' "$BENCH_DIR/out.log"; then
  cat "$BENCH_DIR/out.log" >&2
  echo "EXPORT_FAIL: exported build did not run the benchmark of the island scene" >&2
  exit 1
fi
grep -E '^BENCH_ENV' "$BENCH_DIR/out.log" || true
# Start script with the local AI service (test package): the service runs from this repository.
# A1787 (B2824): the game keeps its data in daten/ next to itself; Godot's own log goes there too - also when the
# game falls back to Documents/GlassWorld because the folder is protected (then Godot cannot write this log; review GW5 #503).
LOG_ARG='--log-file "%%~dp0log\godot.log"'
WORLD_LINE=""
if [[ -n "$WORLD" ]]; then
  WORLD_LINE="set GLASSWORLD_WORLD=$WORLD"$'\r\n'
fi
printf '@echo off\r\nrem GlassWorld mit lokaler KI starten (Testpaket). Der KI-Dienst laeuft aus dem Repository.\r\nset GLASSWORLD_AI=live\r\nset GLASSWORLD_AI_ROOT=%s\r\n%sstart "" "%%~dp0GlassWorld.exe" '"$LOG_ARG"'\r\n' "$ROOT" "$WORLD_LINE" > "$OUT/Start-mit-KI.cmd"
printf '@echo off\r\nrem GlassWorld ohne KI starten (Routine-Modus, zum Vergleich).\r\n%sstart "" "%%~dp0GlassWorld.exe" '"$LOG_ARG"'\r\n' "$WORLD_LINE" > "$OUT/Start-ohne-KI.cmd"
# A1743 (B2787): a world runs without graphics as fast as the computer can, then it is in the menu's world list.
cat > "$OUT/Schnelldurchlauf.cmd" <<'CMD'
@echo off
rem Schnelldurchlauf (B2787): eine Welt ohne Grafik so schnell wie der Rechner kann, mit oder ohne KI.
rem Danach im Spiel: Hauptmenue - Welten - die Welt laden. Ohne KI rechnet nur der Prozessor.
set TAGE=
set /p TAGE=Wie viele Spieltage? [10]
if "%TAGE%"=="" set TAGE=10
set KI=
set /p KI=Mit KI? (j/n) [n]
set AI=off
if /i "%KI%"=="j" set AI=on
set SEED=
set /p SEED=Seed (leer = zufaellig):
set SEEDARG=
if not "%SEED%"=="" set SEEDARG=--seed %SEED%
rem A1787: the worlds go where this game keeps its data (daten next to it).
set GLASSWORLD_DATA=%~dp0daten
cd /d "@ROOT@"
uv run python tools/schnelldurchlauf/run.py --days %TAGE% --ai %AI% %SEEDARG%
pause
CMD
sed -i -e "s|@ROOT@|$ROOT|" -e 's/$/\r/' "$OUT/Schnelldurchlauf.cmd"
cat > "$OUT/Schnelldurchlauf-LIESMICH.txt" <<'TXT'
Schnelldurchlauf (B2787)

Doppelklick auf Schnelldurchlauf.cmd. Es fragt:
- Wie viele Spieltage (Vorgabe 10),
- Mit KI? j/n (Vorgabe n),
- Seed (leer = zufaellig).

Die Welt laeuft ohne Grafik, so schnell der Rechner kann. Sie speichert nach jedem Spieltag und am
Ende und schreibt Lern-Protokoll und Ablauf-Protokoll nach log\welten\<Welt> neben dem Spiel.
Ohne KI rechnet nur der Prozessor (gemessen 16.11.2026: etwa 5 bis 10 Spieltage je Minute, je nach Last des Rechners; dazu etwa 20 s Start). Mit KI arbeitet die
Grafikkarte fuer die KI (etwa 1 Spieltag je Minute).

Danach: Spiel starten (Start-mit-KI.cmd oder Start-ohne-KI.cmd) -> Hauptmenue -> Welten -> die Welt
"Schnell <Seed>" laden und mit Grafik weiterspielen. Eine vorhandene Welt wird nie ueberschrieben.
Waehrend eines Laufs mit KI bitte kein Spiel mit KI offen haben (beide brauchen den KI-Dienst).

Tempo per Befehlszeile (Marcel W2271): Das Spiel startet eine Welt immer mit normalem Tempo; im Menue gibt es
dafuer keine Einstellung. Fuer lange Laeufe mit Fenster kann die Befehlszeile ein Tempo setzen:
  GlassWorld.exe -- --speed=16        (Tempo x16; erlaubt sind 0 = Pause, 1 = normal und die schnellen Stufen)
  GlassWorld.exe -- --run-s=600       (10 Minuten im schnellsten Tempo, dann speichern und beenden)
Der Schnelldurchlauf oben rechnet ohne Fenster immer so schnell er kann.
TXT
sed -i -e 's/$/\r/' "$OUT/Schnelldurchlauf-LIESMICH.txt"
# The AI service's environment is made now, not at the first start (TL #24536): uv would build it there in
# minutes while the game waits 60 s, and the first start "with AI" would run without AI. SKIP_UV_SYNC=1 skips it.
if [[ "${SKIP_UV_SYNC:-}" != "1" ]]; then
  if ! command -v uv >/dev/null 2>&1; then
    echo "EXPORT_FAIL: uv not found - the AI service environment cannot be prepared (set SKIP_UV_SYNC=1 to skip)" >&2
    exit 1
  fi
  if ! (cd "$ROOT" && uv sync --frozen); then
    echo "EXPORT_FAIL: uv sync --frozen failed in $ROOT" >&2
    exit 1
  fi
  echo "UV_SYNC_OK $ROOT"
fi
echo "EXPORT_OK $OUT/GlassWorld.exe"
