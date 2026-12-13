import type { ActivityRun } from "@/models/activity/activity-model";
import { playedSlowerThanLevel } from "@/models/activity/run-speed";

export type RunOutcome = "clear" | "finished" | "failed" | "quit" | "unknown";

type ProgressRun = Pick<ActivityRun, "startTile" | "lastTile" | "floorCount">;

/**
 * Percent of the level reached at a tile, rounded down like ADOFAI's fail screen, so only a run
 * that reached the end shows 100%. Used everywhere in the UI.
 */
export function tileProgressPercent(tile: number, floorCount: number) {
  // Multiply first: integer tiles keep the quotient exact, so 29 of 100 tiles stays 29, not 28.
  return Math.min(100, Math.floor((Math.max(0, tile) * 100) / Math.max(1, floorCount)));
}

export function runEndTile(run: ProgressRun) {
  return Math.max(run.startTile, run.lastTile ?? run.startTile);
}

export function runStartPercent(run: ProgressRun) {
  return tileProgressPercent(run.startTile, run.floorCount);
}

export function runEndPercent(run: ProgressRun) {
  return tileProgressPercent(runEndTile(run), run.floorCount);
}

/**
 * A clear is a full run from tile zero at the level's own speed or faster. A No-Fail run counts
 * too when nothing in it would have ended a normal run (no Miss, no Overload). Reaching the end
 * any other way, like a slowed-down run, is "finished", so players can tell practice from a
 * submittable clear.
 */
export function runOutcome(
  run: Pick<
    ActivityRun,
    | "result"
    | "startTile"
    | "noFailMode"
    | "judgmentCounts"
    | "effectivePitch"
    | "levelPitchPercent"
  >,
): RunOutcome {
  const result = run.result.toLowerCase();
  if (result === "cleared" || result === "completed")
    return run.startTile === 0 && survivedWithoutNoFail(run) && !playedSlowerThanLevel(run)
      ? "clear"
      : "finished";
  if (result === "failed") return "failed";
  if (result === "aborted") return "quit";
  return "unknown";
}

/** Misses and overloads end a normal run; without counts a No-Fail run can't be trusted. */
function survivedWithoutNoFail(run: Pick<ActivityRun, "noFailMode" | "judgmentCounts">) {
  if (!run.noFailMode) return true;
  const counts = run.judgmentCounts;
  return Boolean(counts) && (counts?.Miss ?? 0) === 0 && (counts?.Overload ?? 0) === 0;
}

export function runDurationMs(run: Pick<ActivityRun, "startedAtUtc" | "endedAtUtc">) {
  if (!run.endedAtUtc) return null;
  const started = Date.parse(run.startedAtUtc);
  const ended = Date.parse(run.endedAtUtc);
  if (!Number.isFinite(started) || !Number.isFinite(ended) || ended < started) return null;
  return ended - started;
}

/** `m:ss` for short spans, `h:mm:ss` past an hour. */
export function formatDuration(durationMs: number | null) {
  if (durationMs === null) return null;
  const totalSeconds = Math.round(durationMs / 1000);
  const hours = Math.floor(totalSeconds / 3600);
  const minutes = Math.floor((totalSeconds % 3600) / 60);
  const seconds = String(totalSeconds % 60).padStart(2, "0");
  return hours > 0
    ? `${hours}:${String(minutes).padStart(2, "0")}:${seconds}`
    : `${minutes}:${seconds}`;
}
