#!/bin/bash
# Runs every validator headlessly, one Unity launch each, and prints a PASS/FAIL table.
#
#   Tools/validate-all.sh                 all of them (about 1.5-2.5 hours)
#   Tools/validate-all.sh Intake Claw     only the ones whose name contains "Intake" or "Claw"
#
# Close the Unity editor first: with the project open, a batch run silently does nothing.
# Logs go to Logs/validate/<entry>.log; a Play session also writes <entry>.txt, one line per claim.
# The table is saved as Logs/validate/summary.txt.
set -u
cd "$(dirname "$0")/.."
V=$(awk '/m_EditorVersion:/ {print $2}' ProjectSettings/ProjectVersion.txt)
UNITY=${UNITY:-$HOME/$V/Unity.app/Contents/MacOS/Unity}
[ -x "$UNITY" ] || UNITY=/Applications/Unity/Hub/Editor/$V/Unity.app/Contents/MacOS/Unity
[ -x "$UNITY" ] || { echo "Unity $V not found; set UNITY=/path/to/Unity"; exit 2; }
L=Logs/validate; mkdir -p $L

# Edit-mode checks. PhysicsEngine goes first: if physics is off, nothing after it means anything.
EDIT="PhysicsEngineValidation.RunBatchValidate AiGoalValueValidation.RunBatchValidate AiGoalTaskValidation.RunBatchValidate AiToggleTaskValidation.RunBatchValidate AiLoadTaskValidation.RunBatchValidate
AiBlockTaskValidation.RunBatchValidate AiChooserValidation.RunBatchValidate AiAssignmentValidation.RunBatchValidate AiPlayerGuessValidation.RunBatchValidate AiMakeWayValidation.RunBatchValidate AiDifficultyValidation.RunBatchValidate AiTwoVsTwoSessionValidation.RunBatchValidate
CameraViewSessionValidation.RunBatchValidate
AiInputIsolationValidation.RunBatchValidate AiRobotBodyValidation.RunBatchValidate
AiNavigationValidation.RunBatchValidate CascadeBuilderValidation.RunBatchValidate
ChainBuilderValidation.RunBatchValidate ChassisLeanValidation.RunBatchValidate
ClawBuilderValidation.RunBatchValidate ControlStyleValidation.RunBatchValidate
ControllerConfigLayoutValidation.RunBatchValidate DefaultBindingsValidation.RunBatchValidate
DriveFeelValidation.RunBatchValidate DrivetrainRigValidation.RunBatchValidate
FieldAtRestValidation.RunBatchValidateMain FieldAtRestValidation.RunBatchValidateLite
FieldFeatureValidation.RunBatch
GoalEntrapmentValidation.RunBatchValidate GoalShellValidation.RunBatchValidate
HomeSceneValidation.RunBatchValidate IgnoreFieldFloorValidation.RunBatchValidate
IntakeAnchorValidation.RunBatchValidate IntakeBuilderValidation.RunBatchValidate
IntakeCarryValidation.RunBatchValidate IntakeHandoffValidation.RunBatchValidate
JointAnchorValidation.RunBatchValidate LiftMotionValidation.RunBatchValidate
LiftStallValidation.RunBatchValidate
MatchLoadValidation.RunBatchValidate MatchValidation.RunBatchValidate
MeshDecimationValidation.RunBatchValidate MeshRobotValidation.RunBatchValidateMeshRobot
ModelStoreValidation.RunBatchValidate MotorIdleHoldValidation.RunBatchValidate
MovingTurnValidation.RunBatchValidate NonSupportingLinkValidation.RunBatchValidate
PaintedTapeValidation.RunBatchValidate PassiveArmValidation.RunBatchValidate
PerfOverlayValidation.RunBatchValidate PhysicalScoringValidation.RunBatchValidate
PieceMeshFitValidation.RunBatchValidate PieceStickValidation.RunBatchValidate
RobotBundleValidation.RunBatchValidate
RobotInboxValidation.RunBatchValidate RobotPhysicsValidation.RunBatchValidate
RobotResetValidation.RunBatch RobotVisibilityValidation.RunBatchValidate
ScoringDropValidation.RunBatchValidate ScoringFeelValidation.RunBatchValidate StartingPoseValidation.RunBatchValidate
StoreScreenshotValidation.RunBatchValidate TileSeamValidation.RunBatchValidate
TipOverValidation.RunBatchValidate WheelTyreValidation.RunBatchValidate
SaveRobotPrefab.RunBatchValidate UrdfValidation.RunBatchValidateTestbot
UrdfValidation.RunBatchValidateMechanisms UrdfValidation.RunBatchValidateMassFromGeometry
UrdfValidation.RunBatchValidateJointTool"
# Real Play sessions: no -quit, the session exits the editor itself when its claims are in.
PLAY="RobotShapeSessionValidation.RunBatch AiPlaySessionValidation.RunBatch AiDriveSessionValidation.RunBatch
AiDriveSessionValidation.RunBatchStuck AiPickupSessionValidation.RunBatch
AiScoreSessionValidation.RunBatch MatchPlaySessionValidation.RunBatch
MatchClockSessionValidation.RunBatch AiGoalTaskSessionValidation.RunBatch AiToggleTaskSessionValidation.RunBatch AiLoadTaskSessionValidation.RunBatch
AiBlockTaskSessionValidation.RunBatch AiChooserSessionValidation.RunBatch AiPinSessionValidation.RunBatch
AiFollowSessionValidation.RunBatch AiTwoVsTwoSessionValidation.RunBatch AiTwoVsTwoSessionValidation.RunBatchAtGoal AiTwoVsTwoSessionValidation.RunBatchRivals AiTwoVsTwoSessionValidation.RunBatchTalk
AiPlayerGuessValidation.RunBatch AiPlayerGuessValidation.RunBatchTrips AiAllySessionValidation.RunBatch AiAllySessionValidation.RunBatchMatch AiAllySessionValidation.RunBatchAside AiAllySessionValidation.RunBatchWord
CameraViewSessionValidation.RunBatch MatchLoadSupplySessionValidation.RunBatch SkillsSessionValidation.RunBatch
ClawPreloadSessionValidation.RunBatch MatchLineupSessionValidation.RunBatch AiRobotsSessionValidation.RunBatch
AiBlockHeldSessionValidation.RunBatch AiAggressionSessionValidation.RunBatch
AiDrivingSessionValidation.RunBatch AiPinSessionValidation.RunBatchSlow"

free_pct() { memory_pressure 2>/dev/null | awk -F': ' '/free percentage/ {print int($2)}'; }
wait_for_memory() {   # up to 10 minutes for 15% free memory; give up rather than swap the Mac to death
  for _ in $(seq 40); do [ "$(free_pct)" -ge 15 ] 2>/dev/null && return 0; sleep 15; done
  echo "Memory stayed under 15% free: close some apps and run again."; return 1
}

if pgrep -f "$V/Unity.app/Contents/MacOS/Unity" > /dev/null; then
  echo "Unity is running (the editor, or another batch run). Close it first."; exit 2
fi
rm -f Temp/UnityLockfile   # a crashed batch run leaves this behind, and nothing is running now

run() {   # $1 = Class.Method, $2 = edit|play
  local e=$1 log=$L/$1.log out=$L/$1.txt pid code line
  wait_for_memory || exit 3
  rm -f "$log" "$out"
  if [ "$2" = play ]; then
    "$UNITY" -batchmode -nographics -projectPath "$PWD" -executeMethod "$e" -aiPlayOut "$out" -logFile "$log" &
  else
    "$UNITY" -batchmode -quit -projectPath "$PWD" -executeMethod "$e" -logFile "$log" &
  fi
  pid=$!
  ( sleep 1800; kill -9 $pid 2>/dev/null ) & local watchdog=$!
  wait $pid; code=$?
  { pkill -P $watchdog sleep; kill $watchdog; wait $watchdog; } 2>/dev/null
  if [ "$2" = play ]; then line=$(grep -m1 "PLAY RESULT" "$out" 2>/dev/null)
  else line=$(grep -E "PASSED|FAILED" "$log" 2>/dev/null | grep -v -E "Licensing|^\(Filename|:RunBatch" | head -1); fi
  [ -z "$line" ] && line=$(grep -m1 -E "Exception|error CS" "$log" 2>/dev/null)
  [ -z "$line" ] && line="(no summary line: see $log)"
  printf "%-4s %-52s %s\n" "$([ $code -eq 0 ] && echo PASS || echo FAIL)" "$e" "${line:0:150}" | tee -a $L/summary.txt
  rm -f Temp/UnityLockfile
}

want() {   # no names given = all of them
  [ ${#FILTERS[@]} -eq 0 ] && return 0
  for f in "${FILTERS[@]}"; do [[ $1 == *"$f"* ]] && return 0; done
  return 1
}
FILTERS=("$@")
: > $L/summary.txt
for e in $EDIT; do want "$e" && run "$e" edit; done
for e in $PLAY; do want "$e" && run "$e" play; done
echo; echo "$(grep -c '^PASS' $L/summary.txt) passed, $(grep -c '^FAIL' $L/summary.txt) failed  (Logs/validate/summary.txt)"
