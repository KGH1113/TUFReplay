#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_ROOT="$(cd "$TASK_DIR/../../.." && pwd)"
# shellcheck source=../../lib/guards.sh
source "$TASK_DIR/../../lib/guards.sh"
cd "$PROJECT_ROOT"

generator="./node_modules/@adofai-ipc/typespec/bin/adofai-ipc.mjs"
if [[ ! -f "$generator" ]]; then
  command -v bun >/dev/null || fail "Missing IPC generator. Install Bun and run 'bun install --frozen-lockfile' in $PROJECT_ROOT."
  printf 'Installing IPC build dependencies from bun.lock...\n'
  bun install --frozen-lockfile
  [[ -f "$generator" ]] || fail "Missing $generator after bun install. Include development dependencies."
fi

if command -v node >/dev/null; then
  runtime=(node)
elif command -v bun >/dev/null; then
  # Override the generator's Node shebang when running with Bun.
  runtime=(bun --bun)
else
  fail "The IPC generator needs Node.js 22+ or Bun on PATH."
fi

exec "${runtime[@]}" "$generator" generate --config adofai-ipc.config.json "$@"
