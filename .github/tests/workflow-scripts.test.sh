#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Every workflow's run: scripts parse (bash -n). Bash only parses the part of a script it reaches, so a quoting slip in a
# step that tests don't run would otherwise only show when that step runs. ${{ }} expressions are read as a plain word.
# Usage: workflow-scripts.test.sh [folder of workflows]; with none, it first checks itself on made-up workflows.
set -euo pipefail

# Prints each script of a workflow, one at a time, to files named <out>/<n>.sh, and their names.
extract() {
  local file=$1 out=$2
  awk -v out="$out" '
    function flush() { if (body != "") { n++; f = out "/" n ".sh"; printf "%s", body > f; close(f); print f "\t" start } body = ""; inblock = 0 }
    {
      line = $0
      if (inblock) {
        match(line, /^ */); ind = RLENGTH
        if (line ~ /^ *$/) { body = body "\n"; next }
        if (ind <= keyind) { flush() }
        else {
          if (blockind < 0) blockind = ind
          body = body substr(line, blockind + 1) "\n"; next
        }
      }
      if (match(line, /^ *(- )?run: *[|>][-+]? *$/)) {
        match(line, /run:/); keyind = RSTART - 1; inblock = 1; blockind = -1; start = NR; next
      }
      if (match(line, /^ *(- )?run: */)) {
        rest = substr(line, RLENGTH + 1); n++; f = out "/" n ".sh"; print rest > f; close(f); print f "\t" NR
      }
    }
    END { flush() }
  ' "$file" | while IFS=$'\t' read -r f at; do
    sed -i 's/\${{[^}]*}}/x/g' "$f"
    printf '%s\t%s\n' "$f" "$at"
  done
}

# Checks every workflow in a folder; prints each script that doesn't parse and returns 1 if any.
check() {
  local dir=$1 bad=0 tmp
  tmp=$(mktemp -d)
  for wf in "$dir"/*.yml; do
    rm -f "$tmp"/*.sh
    while IFS=$'\t' read -r f at; do
      if ! err=$(bash -n "$f" 2>&1); then
        echo "$(basename "$wf"): the run: script at line $at doesn't parse: ${err##*: line }"
        bad=1
      fi
    done < <(extract "$wf" "$tmp")
  done
  rm -rf "$tmp"
  return $bad
}

if [ $# -gt 0 ]; then
  check "$1"
  exit
fi

# Self-test: a made-up workflow with a good script, a one-line run, an expression, and the slip this test was written for.
t=$(mktemp -d)
trap 'rm -rf "$t"' EXIT
cat > "$t/good.yml" <<'YAML'
jobs:
  a:
    steps:
      - run: echo "one line"
      - name: Block
        env:
          X: ${{ github.ref }}
        run: |
          if [ "${{ github.event_name }}" = push ]; then
            text=${text:-"the run's log"}
          fi

          echo "after a blank line"
      - name: Next
        run: echo done
YAML
cat > "$t/bad.yml" <<'YAML'
jobs:
  a:
    steps:
      - name: Slip
        run: |
          text=${text:-Refused: the run's log says why}
          echo "today's main"
YAML
mkdir "$t/goodonly" && cp "$t/good.yml" "$t/goodonly/"
mkdir "$t/badonly" && cp "$t/bad.yml" "$t/badonly/"
fail=0
if ! check "$t/goodonly" >/dev/null; then echo "FAIL: a good workflow was refused"; fail=1; fi
if out=$(check "$t/badonly"); then echo "FAIL: the unquoted apostrophe in \${:-} passed"; fail=1
elif [[ $out != *"bad.yml: the run: script at line 5"* ]]; then echo "FAIL: wrong report: $out"; fail=1; fi
[ $fail = 0 ] || exit 1
echo "self-test passed"

# The real workflows.
check "$(dirname "$0")/../workflows"
echo "every workflow's run: scripts parse"
