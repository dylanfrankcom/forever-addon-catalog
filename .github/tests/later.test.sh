#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Tests .github/later.sh (with a stub gh that records its calls) and .github/closed-keys.sh (the no-record and
# reopening rules /later relies on): run with `bash .github/tests/later.test.sh`. closed-keys.sh needs jq; without it
# those cases are skipped (the PR check's runner has it).
set -u
dir=$(cd "$(dirname "$0")/.." && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0
mkdir -p "$work/bin"
cat > "$work/bin/gh" <<'EOF'
#!/usr/bin/env bash
echo "$*" >> "$GH_LOG"
if [ "$1 $2" = "pr view" ]; then echo "$GH_PR"; fi
EOF
chmod +x "$work/bin/gh"
expect() {
  if [ "$2" = "$3" ]; then echo "ok   $1"; else echo "FAIL $1: got '$2', expected '$3'"; failures=$((failures + 1)); fi
}
# later <body> <login> <association> <the pull request as "state ref author">: what gh was asked to change.
later() {
  : > "$work/log"
  (PATH="$work/bin:$PATH" GH_LOG="$work/log" GH_PR="$4" BODY="$1" LOGIN="$2" ASSOCIATION="$3" OWNER=owner PR=7 bash "$dir/later.sh" > /dev/null)
  grep -E '^pr (edit|close)' "$work/log" | cut -d' ' -f1-4 | tr '\n' ';'
}
dossier="OPEN reports/dossier/x app/github-actions"

expect "the owner's /later labels it not-for-now and closes it" "$(later "/later" owner OWNER "$dossier")" "pr edit 7 --add-label;pr close 7 --delete-branch;"
expect "a claim's too" "$(later " /later " owner OWNER "OPEN reports/claim/x/y app/github-actions")" "pr edit 7 --add-label;pr close 7 --delete-branch;"
expect "a version's too" "$(later "/later" owner OWNER "OPEN reports/version/x/github/forever app/github-actions")" "pr edit 7 --add-label;pr close 7 --delete-branch;"
expect "an add-on's details too" "$(later "/later" owner OWNER "OPEN reports/details/x app/github-actions")" "pr edit 7 --add-label;pr close 7 --delete-branch;"
expect "housekeeping does nothing" "$(later "/later" owner OWNER "OPEN reports/housekeeping app/github-actions")" ""
expect "anyone else's /later does nothing" "$(later "/later" someone NONE "$dossier")" ""
expect "a collaborator's does nothing" "$(later "/later" someone COLLABORATOR "$dossier")" ""
expect "the owner's login without the owner's association does nothing" "$(later "/later" owner MEMBER "$dossier")" ""
expect "anything but exactly /later does nothing" "$(later "/later please" owner OWNER "$dossier")" ""
expect "a pull request that isn't the workflow's does nothing" "$(later "/later" owner OWNER "OPEN reports/dossier/x someone")" ""
expect "an automatic pull request does nothing" "$(later "/later" owner OWNER "OPEN reports/auto app/github-actions")" ""
expect "a closed one does nothing" "$(later "/later" owner OWNER "CLOSED reports/dossier/x app/github-actions")" ""

if command -v jq >/dev/null; then
  cat > "$work/prs.json" <<'EOF'
[
 {"number":1,"state":"CLOSED","closedAt":"2026-12-01T00:00:00Z","labels":[{"name":"not-for-now"}],"body":"<!-- exception: entry:later -->"},
 {"number":2,"state":"CLOSED","closedAt":"2026-10-01T00:00:00Z","labels":[{"name":"not-for-now"}],"body":"<!-- exception: entry:old -->"},
 {"number":3,"state":"CLOSED","closedAt":"2026-10-01T00:00:00Z","labels":[],"body":"<!-- exception: entry:no -->"},
 {"number":4,"state":"OPEN","closedAt":null,"labels":[],"body":"<!-- exception: entry:open -->"},
 {"number":5,"state":"CLOSED","closedAt":"2026-10-01T00:00:00Z","labels":[],"body":"<!-- exception: version:kept:W1sidmVyc2lvbiIsImdpdGh1Yi9mb3JldmVyLzIuMCJdXQ -->"}
]
EOF
  expect "closed with /later isn't proposed again for four weeks; a no never is; an old not-for-now may come back" \
    "$(bash "$dir/closed-keys.sh" closed 2026-11-04T00:00:00Z "$work/prs.json" | tr '\n' ' ')" "entry:later entry:no version:kept:W1sidmVyc2lvbiIsImdpdGh1Yi9mb3JldmVyLzIuMCJdXQ "
  expect "closed with /later is never a no" "$(bash "$dir/closed-keys.sh" declinable "$work/prs.json" | tr '\n' ' ')" "3 5 "
  expect "a pull request's key" "$(bash "$dir/closed-keys.sh" key 3 "$work/prs.json")" "entry:no"
  expect "a version's key is kept as it is" "$(bash "$dir/closed-keys.sh" key 5 "$work/prs.json")" "version:kept:W1sidmVyc2lvbiIsImdpdGh1Yi9mb3JldmVyLzIuMCJdXQ"
else
  echo "skip closed-keys.sh: no jq"
fi

[ "$failures" = 0 ] && echo "All later cases passed." || { echo "$failures failed."; exit 1; }
