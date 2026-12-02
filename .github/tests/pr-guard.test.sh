#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Tests .github/pr-guard.sh against throwaway local repos, with the guard's command replaced by a stub that records what
# it was given: run with `bash .github/tests/pr-guard.test.sh`.
set -u
script=$(cd "$(dirname "$0")/.." && pwd)/pr-guard.sh
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0
bot="41898282+github-actions[bot]@users.noreply.github.com"
cat > "$work/stub.sh" <<'EOF'
#!/usr/bin/env bash
# Records its arguments, the changed list and the base files, then passes unless STUB_FAIL is set.
echo "$*" > "$STUB_OUT/args"
while [ $# -gt 0 ]; do
  case "$1" in
    --changed) cp "$2" "$STUB_OUT/changed"; shift ;;
    --base) (cd "$2" && find . -type f | sort | while read -r f; do echo "$f=$(cat "$f")"; done) > "$STUB_OUT/base"; shift ;;
  esac
  shift
done
[ -z "${STUB_FAIL:-}" ]
EOF

# A remote with main, and a branch whose first commit is by $1 (writing overrides/x.json), then a person's commit.
setup() {
  rm -rf "$work/remote.git" "$work/run" "$work/out"; mkdir -p "$work/out"
  git init -q --bare -b main "$work/remote.git"
  git clone -q "$work/remote.git" "$work/run" 2>/dev/null
  cd "$work/run" || exit 1
  git config user.name t; git config user.email t@t
  echo '{}' > README.md; git add -A; git commit -q -m base; git push -q origin main
  git switch -q -c reports/dossier/x
  mkdir -p overrides; echo 'written' > overrides/x.json
  git add -A; git -c user.email="$1" commit -q -m first
  echo 'edited' > overrides/x.json; git commit -qam second
  cd - >/dev/null || exit 1
}
run() { (cd "$work/run" && STUB_OUT="$work/out" GUARD="bash $work/stub.sh" bash "$script" "$@" "$(git rev-parse HEAD)" "$ref" > "$work/log" 2>&1); }
expect() {
  if [ "$2" = "$3" ]; then echo "ok   $1"; else echo "FAIL $1: got '$2', expected '$3'"; cat "$work/log"; failures=$((failures + 1)); fi
}

setup "$bot"; ref=reports/dossier/x
run dossier main; expect "the workflow's dossier passes when the guard does" "$?" "0"
expect "it asks the dossier guard about its ID" "$(cut -d' ' -f1-3 "$work/out/args")" "dossier-guard --id x"
expect "it names the changed files" "$(cat "$work/out/changed")" "overrides/x.json"
expect "the base is what the workflow wrote, not the person's edit" "$(cat "$work/out/base")" "./overrides/x.json=written"
STUB_FAIL=1 run dossier main; expect "a refusal fails it" "$?" "1"

run claim main; expect "a claim has no ID" "$?/$(cut -d' ' -f1-2 "$work/out/args")" "0/claim-guard --changed"

ref=reports/dossier/Bad_ID
rm -f "$work/out/args"; run dossier main; expect "a branch that isn't an add-on ID is refused before the guard" "$?/$([ -f "$work/out/args" ] && echo ran)" "1/"

ref=reports/claim/x
rm -f "$work/out/args"; run dossier main; expect "a dossier guard on another branch is refused" "$?/$([ -f "$work/out/args" ] && echo ran)" "1/"

setup "someone@example.com"; ref=reports/dossier/x
rm -f "$work/out/args"; run dossier main; expect "a branch that doesn't start with the workflow's commit is refused" "$?/$([ -f "$work/out/args" ] && echo ran)" "1/"

rm -f "$work/out/args"; run other main; expect "an unknown guard is refused" "$?/$([ -f "$work/out/args" ] && echo ran)" "2/"

[ "$failures" = 0 ] && echo "All pr-guard cases passed." || { echo "$failures failed."; exit 1; }
