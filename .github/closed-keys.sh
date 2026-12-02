#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# closed-keys.sh: what the reports workflow remembers of its closed pull requests for the maintainer, from
# `gh pr list --json number,state,body,labels,closedAt` lists:
#   closed <cut> <list>...   the keys not to propose again: every closed one, except one labelled not-for-now (lapsed,
#                            or closed with /later) and closed before <cut> (four weeks ago), which may come back.
#   declinable <list>        the numbers that may be a no: closed and not labelled not-for-now. Only those the
#                            owner closed are recorded in rejected.json (the workflow asks GitHub who closed each).
#   key <number> <list>      that pull request's key.
set -u
key='((.body // "") | capture("<!-- (exception|claim): (?<k>[^ ]+) -->") | if .k | test("^(claim|entry|sites|repo|contested|version|details):") then .k else "claim:" + .k end)?'
later='any(.labels[]; .name == "not-for-now")'
case "${1:-}" in
  closed) cut=$2; shift 2; jq -r --arg cut "$cut" ".[] | select(.state == \"CLOSED\") | select(($later | not) or .closedAt > \$cut) | $key" "$@" ;;
  declinable) jq -r ".[] | select(.state == \"CLOSED\" and ($later | not)) | .number" "$2" ;;
  key) jq -r --argjson n "$2" ".[] | select(.number == \$n) | $key" "$3" ;;
  *) echo "usage: closed-keys.sh closed <cut> <list>... | declinable <list> | key <number> <list>" >&2; exit 2 ;;
esac
