#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# pr-guard.sh <dossier|claim> <base branch> <head commit> <head branch>: the guard for a pull request the reports
# workflow opened, run from a checkout of the head commit with origin/<base branch> fetched.
# - dossier (reports/dossier/<id>, what the rules don't decide): only that add-on's files and the author records, and
#   the workflow's own file only by the CurseForge Project ID the maintainer fills in, once it's filled in.
# - claim (reports/claim/..., from before exceptions): only the CurseForge Project ID the maintainer fills in.
# Both start with the workflow's own commit: what it wrote is the base the guard compares the head with.
# validate.yml runs it when a person pushes to such a branch; the reports workflow runs it on what it pushes itself
# (its own pushes start no workflow) and shows the result on the pull request. GUARD replaces the guard's command in
# tests.
set -u
kind=$1; base=$2; head=$3; ref=$4
guard=${GUARD:-dotnet run scripts/reports.cs --}
case "$kind" in dossier|claim) ;; *) echo "::error::Unknown guard: $kind"; exit 2 ;; esac
first=$(git rev-list --reverse "origin/$base..$head" | head -1)
if [ -z "$first" ] || [ "$(git log -1 --format=%ae "$first")" != "41898282+github-actions[bot]@users.noreply.github.com" ]; then
  echo "::error::This pull request starts with the reports workflow's own commit."
  exit 1
fi
args=()
if [ "$kind" = dossier ]; then
  id="${ref#reports/dossier/}"
  if [ "$id" = "$ref" ] || ! [[ "$id" =~ ^[a-z0-9][a-z0-9-]*$ ]]; then echo "::error::Not an add-on ID: $id"; exit 1; fi
  args=(--id "$id")
fi
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
git diff --name-only "origin/$base...$head" > "$tmp/changed.txt"
mkdir -p "$tmp/written"
while IFS= read -r path; do
  mkdir -p "$tmp/written/$(dirname "$path")"
  git show "$first:$path" > "$tmp/written/$path" 2>/dev/null || rm -f "$tmp/written/$path"
done < "$tmp/changed.txt"
$guard "$kind-guard" "${args[@]}" --changed "$tmp/changed.txt" --base "$tmp/written" --head .
