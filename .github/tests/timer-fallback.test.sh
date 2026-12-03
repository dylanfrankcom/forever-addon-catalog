#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Tests .github/timer-fallback.sh with a stub gh that records its calls: run with `bash .github/tests/timer-fallback.test.sh`.
set -u
dir=$(cd "$(dirname "$0")/.." && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0
mkdir -p "$work/bin"
# GH_COUNT: runs started by the timer in the window ("fail" for an error); GH_OPEN: the open timer-stopped issue.
cat > "$work/bin/gh" <<'EOF'
#!/usr/bin/env bash
echo "$*" >> "$GH_LOG"
case "$1 $2" in
  "api "*created=*) if [ "$GH_COUNT" = fail ]; then exit 1; fi; echo "$GH_COUNT" ;;
  "api "*) echo "2026-12-03T10:15:35Z" ;;
  "issue list") echo "$GH_OPEN" ;;
esac
EOF
chmod +x "$work/bin/gh"
expect() {
  if [ "$2" = "$3" ]; then echo "ok   $1"; else echo "FAIL $1: got '$2', expected '$3'"; failures=$((failures + 1)); fi
}
# fallback <event> <count> <open issue> [window]: the output, then what gh was asked to change.
fallback() {
  : > "$work/log"; : > "$work/out"
  (PATH="$work/bin:$PATH" GH_LOG="$work/log" GH_COUNT="$2" GH_OPEN="$3" EVENT="$1" WORKFLOW=check.yml WINDOW="${4:-75}" \
    GH_REPO=owner/repo RUN_URL=https://example.invalid/run GITHUB_OUTPUT="$work/out" GITHUB_STEP_SUMMARY=/dev/null \
    bash "$dir/timer-fallback.sh" > /dev/null)
  echo "$(cat "$work/out")|$(grep -E '^issue (create|comment|close)|^label create' "$work/log" | cut -d' ' -f1-2 | tr '\n' ';')"
}

expect "a run started by the timer or by hand never asks" "$(fallback workflow_dispatch 0 "")" "run=true|"
expect "...and nothing was asked of GitHub" "$(wc -l < "$work/log" | tr -d ' ')" "0"
expect "a cron run stands down when the timer started it" "$(fallback schedule 1 "")" "run=false|"
expect "...and closes the timer-stopped issue" "$(fallback schedule 2 7)" "run=false|issue close;"
expect "a cron run with no timer run goes ahead and opens the issue" "$(fallback schedule 0 "")" "run=true|label create;issue create;"
expect "...or comments on the one already open" "$(fallback schedule 0 7)" "run=true|issue comment;"
expect "it asks about the window it was given" "$(fallback schedule 1 "" 30 > /dev/null; grep -c 'workflows/check.yml/runs?event=workflow_dispatch&created=%3E%3D' "$work/log")" "1"
expect "when GitHub can't be asked, the run goes ahead and no issue is opened" "$(fallback schedule fail "")" "run=true|"
expect "a bad window goes ahead without asking" "$(fallback schedule 1 "" "30; rm" )" "run=true|"

if [ "$failures" -gt 0 ]; then echo "$failures failed"; exit 1; fi
echo "All passed."
