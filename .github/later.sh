#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# later.sh: closes one of the reports workflow's pull requests for the maintainer (reports/dossier/..., reports/claim/...,
# reports/version/..., reports/details/...)
# as "not for now" at the repository owner's comment "/later", without recording a no. It's labelled not-for-now and
# closed, as a dossier left alone for four weeks is: the reports workflow then neither records it in rejected.json
# (only an unlabelled one the owner closed is a no) nor proposes it again for four weeks.
# Reads BODY (the comment), LOGIN and ASSOCIATION (its author), OWNER (the repository's owner) and PR (its number) from
# the environment, never from a command line; does nothing for anything else.
set -u
if [ "${LOGIN:-}" != "${OWNER:-}" ] || [ -z "${OWNER:-}" ] || [ "${ASSOCIATION:-}" != OWNER ]; then
  echo "Not the repository's owner: nothing done."; exit 0
fi
if ! [[ "${BODY:-}" =~ ^[[:space:]]*/later[[:space:]]*$ ]]; then
  echo "Not /later: nothing done."; exit 0
fi
pr=$(gh pr view "$PR" --json state,headRefName,author --jq '[.state, .headRefName, .author.login] | join(" ")') || { echo "::error::Couldn't read pull request $PR."; exit 1; }
read -r state ref author <<< "$pr"
if [ "$state" != OPEN ] || [ "$author" != "app/github-actions" ] || ! [[ "$ref" =~ ^reports/(dossier|claim|version|details)/ ]]; then
  echo "Not an open pull request of the reports workflow's for the maintainer: nothing done."; exit 0
fi
gh label create not-for-now --color EDEDED --description "Closed by itself after four weeks untouched; may be proposed again" 2>/dev/null || true
gh pr edit "$PR" --add-label not-for-now >/dev/null || { echo "::error::Couldn't label pull request $PR; left open."; exit 1; }
gh pr close "$PR" --delete-branch --comment "Closed as not for now, at the maintainer's request. It isn't remembered as a no: it isn't proposed again for four weeks, and may come back after that." >/dev/null
echo "Closed $PR as not for now."
