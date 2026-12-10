#!/bin/bash
# Full UI regression: builds the harness, runs every mode, writes out/regress-summary.txt.
# Run from Git Bash on a Windows desktop session. See README.md.
cd "$(dirname "$0")"
. ./dotnet-env.sh
dotnet build -nologo -v q || { echo "harness build failed"; exit 1; }
mkdir -p out
: > out/regress-summary.txt
DATA=bin/Debug/Data
# Start from an empty session: panes and tabs left by single-mode runs must not leak into the first tests.
rm -f "$DATA/sessions.json" "$DATA/sessions.json.bak"
for m in treeperf smallfixes reloadkeep search renameperf previewperf copyperf movewatched movefallback closeprompt queuebar clipboard newfolder targetrefresh targetcapture thumbjobs renamewatched tagfollow dialogbusy renamejump drives fitcolumns favdock viewswitch tabselect tiles listkeys keyscope dropresult pathsafety; do
  # targetrefresh needs its offline tab to be the only one probing the share: start it from an empty session.
  [ "$m" = targetrefresh ] && rm -f "$DATA/sessions.json" "$DATA/sessions.json.bak"
  HARNESS_TIMEOUT_S=400 timeout 430 ./bin/Debug/OrbitHarness.exe $m "$(pwd)/out" > "out/reg-$m.log" 2>&1
  code=$?
  pass=$(grep -c "PASS " "out/reg-$m.log"); fail=$(grep -c "FAIL \|EXCEPTION\|SCRIPT ERROR\|TIMEOUT" "out/reg-$m.log")
  skip=$(grep -c "SKIP " "out/reg-$m.log")
  echo "$m exit=$code pass=$pass fail=$fail skip=$skip" >> out/regress-summary.txt
done
# offline last, after a pause: Windows remembers an unreachable share for a while (SMB negative cache),
# which makes the first probe in this mode faster than the test expects. Run it alone after ~2 min idle if it flakes.
sleep 20
HARNESS_TIMEOUT_S=400 timeout 430 ./bin/Debug/OrbitHarness.exe offline "$(pwd)/out" > "out/reg-offline.log" 2>&1
code=$?; echo "offline exit=$code pass=$(grep -c 'PASS ' out/reg-offline.log) fail=$(grep -c 'FAIL \|EXCEPTION\|SCRIPT ERROR\|TIMEOUT' out/reg-offline.log) skip=$(grep -c 'SKIP ' out/reg-offline.log)" >> out/regress-summary.txt
echo DONE >> out/regress-summary.txt
cat out/regress-summary.txt
