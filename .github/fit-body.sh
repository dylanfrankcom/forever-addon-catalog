#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# fit-body.sh <file> [limit]: shortens a pull request or issue body, in place, to fit GitHub's limit (65,536 characters;
# 60,000 bytes by default, which is never more characters than that). A body that fits is left alone. One that doesn't
# keeps its first whole lines, then says how many lines were left out and where to see every change, then every
# <!-- ... --> mark from the lines left out, unchanged: the workflows read those marks (exception and undo keys, counts)
# back from the body, so none is ever cut. What a pull request changes is in its files, which this never touches.
set -euo pipefail
file=$1
limit=${2:-60000}
[ "$(wc -c < "$file")" -le "$limit" ] && exit 0
tmp=$(mktemp)
LC_ALL=C awk -v limit="$limit" '
  function marks(s,   out) {
    out = ""
    while (match(s, /<!--([^-]|-[^-]|--[^>])*-->/)) { out = out substr(s, RSTART, RLENGTH) "\n"; s = substr(s, RSTART + RLENGTH) }
    return out
  }
  { line[NR] = $0; all = all marks($0) }
  END {
    # Room for the marks (all of them, so the dropped ones always fit) and the note.
    budget = limit - length(all) - 300
    used = 0; n = 0
    for (i = 1; i <= NR; i++) {
      if (used + length(line[i]) + 1 > budget) break
      print line[i]; used += length(line[i]) + 1
    }
    kept = i - 1; left = 0; dropped = ""
    for (; i <= NR; i++) { if (line[i] !~ /^[[:space:]]*$/) left++; dropped = dropped marks(line[i]) }
    print ""
    print "…and " left " more lines, left out to fit GitHub'"'"'s limit on a description: every change is in the Files changed tab."
    printf "%s", dropped
  }
' "$file" > "$tmp"
mv "$tmp" "$file"
