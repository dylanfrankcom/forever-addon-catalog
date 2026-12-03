#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Tests .github/fit-body.sh: run with `bash .github/tests/fit-body.test.sh`.
set -u
dir=$(cd "$(dirname "$0")/.." && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0
expect() {
  if [ "$2" = "$3" ]; then echo "ok   $1"; else echo "FAIL $1: got '$2', expected '$3'"; failures=$((failures + 1)); fi
}

printf 'Short body.\n<!-- auto-items: 3 -->\n' > "$work/short.md"
cp "$work/short.md" "$work/short-before.md"
bash "$dir/fit-body.sh" "$work/short.md"
expect "a body that fits is left alone" "$(cmp -s "$work/short.md" "$work/short-before.md" && echo same)" "same"

# 3,000 rows of about 40 bytes (120,000 bytes), every 100th with an undo mark, and an exception key at the end.
{
  echo "## Similar lists"
  for i in $(seq 1 3000); do
    if [ $((i % 100)) -eq 0 ]; then echo "- entry-$i: four picks <!-- undo: {\"key\":\"s-$i\"} -->"; else echo "- entry-$i: four picks, each with a reason"; fi
  done
  echo "<!-- exception: entry:last -->"
} > "$work/long.md"
bash "$dir/fit-body.sh" "$work/long.md" 20000
size=$(wc -c < "$work/long.md")
expect "a long body is cut under the limit" "$([ "$size" -le 20000 ] && echo under)" "under"
expect "it keeps the first lines" "$(sed -n 2p "$work/long.md")" "- entry-1: four picks, each with a reason"
kept=$(grep -c '^- entry-' "$work/long.md")
expect "it says how many lines were left out" "$(grep -c "…and $((3001 - kept)) more lines" "$work/long.md")" "1"
expect "every undo mark survives" "$(grep -o '<!-- undo: [^>]*-->' "$work/long.md" | sort -u | wc -l | tr -d ' ')" "30"
expect "the exception key at the end survives" "$(grep -c '^<!-- exception: entry:last -->$' "$work/long.md")" "1"
expect "no line is cut in half" "$(grep -E '^- entry-[0-9]+' "$work/long.md" | grep -vcE '(reason|-->)$')" "0"
expect "it's cut at the default limit too" "$(printf -- '- a row of text that goes on %s\n' $(seq 1 5000) > "$work/d.md"; [ "$(wc -c < "$work/d.md")" -gt 65536 ] && bash "$dir/fit-body.sh" "$work/d.md"; [ "$(wc -c < "$work/d.md")" -le 60000 ] && echo under)" "under"

if [ "$failures" -gt 0 ]; then echo "$failures failed"; exit 1; fi
echo "All passed."
