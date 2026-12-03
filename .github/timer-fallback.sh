#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# timer-fallback.sh: whether a timed workflow's run should go ahead. A timer outside GitHub starts the timed workflows
# on time through workflow_dispatch; each workflow keeps its own cron only as the fallback, since GitHub runs schedules
# late or skips them. A run started by the cron stands down when the workflow was started by workflow_dispatch within
# WINDOW minutes (the timer's interval plus some slack), so the two never both run.
#
# When a cron run finds none, the timer seems to have stopped: the run goes ahead, and one issue labelled timer-stopped
# says so (a comment on it when it's already open). The first cron run that stands down again closes it.
#
# Reads EVENT (github.event_name), WORKFLOW (the workflow's file name), WINDOW (minutes), GH_REPO and RUN_URL from the
# environment; writes run=true or run=false to $GITHUB_OUTPUT and a line to $GITHUB_STEP_SUMMARY. It never fails the
# run: when GitHub can't be asked, the run goes ahead (better twice than not at all).
set -u
out=${GITHUB_OUTPUT:-/dev/null}
summary=${GITHUB_STEP_SUMMARY:-/dev/null}
go() { echo "run=true" >> "$out"; echo "$1" | tee -a "$summary"; exit 0; }

if [ "${EVENT:-}" != schedule ]; then
  go "Not started by the schedule: it goes ahead."
fi
if ! [[ "${WORKFLOW:-}" =~ ^[a-z0-9-]+\.yml$ ]] || ! [[ "${WINDOW:-}" =~ ^[0-9]+$ ]]; then
  echo "::warning::timer-fallback.sh needs WORKFLOW and WINDOW; the run goes ahead."
  go "Couldn't tell whether the timer started it: it goes ahead."
fi

runs="repos/${GH_REPO}/actions/workflows/${WORKFLOW}/runs?event=workflow_dispatch"
since=$(date -u -d "-${WINDOW} minutes" +%Y-%m-%dT%H:%M:%SZ)
if ! count=$(gh api "${runs}&created=%3E%3D${since}&per_page=1" --jq .total_count 2>/dev/null) || ! [[ "$count" =~ ^[0-9]+$ ]]; then
  echo "::warning::Couldn't list this workflow's runs; the run goes ahead."
  go "Couldn't tell whether the timer started it: it goes ahead."
fi

open=$(gh issue list --label timer-stopped --state open --json number --jq '.[0].number // empty' 2>/dev/null || true)

if [ "$count" -gt 0 ]; then
  echo "run=false" >> "$out"
  echo "The timer started ${WORKFLOW} in the last ${WINDOW} minutes: this scheduled run stands down." | tee -a "$summary"
  if [ -n "$open" ]; then
    gh issue close "$open" --comment "The timer is starting the timed workflows again (${WORKFLOW} was started in the last ${WINDOW} minutes). Closed by ${RUN_URL:-a scheduled run}." >/dev/null \
      || echo "::warning::Couldn't close issue #$open."
  fi
  exit 0
fi

last=$(gh api "${runs}&per_page=1" --jq '.workflow_runs[0].created_at // empty' 2>/dev/null || true)
when="${last:-not in the runs GitHub lists}"
note="The timer hasn't started ${WORKFLOW} in the last ${WINDOW} minutes (last started: ${when}), so GitHub's schedule ran it instead: ${RUN_URL:-a scheduled run}."
if [ -n "$open" ]; then
  gh issue comment "$open" --body "$note" >/dev/null || echo "::warning::Couldn't comment on issue #$open."
else
  gh label create timer-stopped --color D93F0B --description "The timer outside GitHub stopped starting the timed workflows" 2>/dev/null || true
  body="$note

The timed workflows go on running from GitHub's own schedule, which is often late or skipped. Check the timer and its token. This issue closes by itself once the timer starts them again."
  gh issue create --title "The timer hasn't started the timed workflows" --label timer-stopped --label needs-maintainer --body "$body" >/dev/null \
    || echo "::warning::Couldn't open the timer-stopped issue."
fi
go "No run started by the timer in the last ${WINDOW} minutes: this scheduled run goes ahead."
