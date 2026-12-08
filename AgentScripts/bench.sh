#!/bin/bash
# usage: AgentScripts/bench.sh <bench source .cs.txt>   (recompile, build the player, run the bench)
set -e
cd "$(dirname "$0")/.."
cp "$1" Assets/Scripts/BenchTmp.cs
unity command script recompile --project-path . >/dev/null 2>&1 || true
for i in $(seq 1 80); do r=$(unity command script recompile_status --project-path . 2>/dev/null || true); echo "$r" | grep -q 'failed: true' && { echo "$r"; exit 1; }; echo "$r" | grep -qE 'status: (completed|up_to_date)' && break; sleep 3; done
unity status --until-ready --project-path . >/dev/null 2>&1
unity command script run --project-path . --file AgentScripts/Setup.cs --entry AgentSetup.Build --timeout 900 2>&1 | grep -E "executeMs|rror" || { sleep 10; unity status --until-ready --project-path . >/dev/null 2>&1; unity command script run --project-path . --file AgentScripts/Setup.cs --entry AgentSetup.Build --timeout 900 2>&1 | grep -E "executeMs|rror"; }
rm -f Builds/Goteborg/AgentScripts/*.png
timeout 600 Builds/Goteborg/Goteborg.exe -bench -mute -screen-width 1600 -screen-height 900 -screen-fullscreen 0 >/dev/null 2>&1 || true
cat Builds/Goteborg/AgentScripts/log.txt
