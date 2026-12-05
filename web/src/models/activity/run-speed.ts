import type { ActivityRun } from "@/models/activity/activity-model";

/**
 * The speed a run was played at, in percent: the level's pitch times the speed set in game,
 * like the editor's Ctrl+Space speed. A 100% level played with Ctrl+Space at 75% is 75.
 * Runs without the played speed show the level's pitch.
 */
export function runSpeedPercent(
  run: Pick<ActivityRun, "effectivePitch" | "levelPitchPercent">,
): number | null {
  const pitch = run.effectivePitch;
  if (typeof pitch === "number" && Number.isFinite(pitch) && pitch > 0)
    return Math.round(pitch * 10_000) / 100;
  return run.levelPitchPercent ?? null;
}

/** Float pitches miss the level's pitch by a hair; only a drop past 0.01% is slower. */
const FULL_SPEED_FLOOR = 0.9999;

/**
 * Whether the run played below the level's own pitch, like Ctrl+Space at 75% or a slower speed
 * trial. A run without both pitches counts as full speed, like the recorder's clear rule.
 */
export function playedSlowerThanLevel(
  run: Pick<ActivityRun, "effectivePitch" | "levelPitchPercent">,
) {
  const played = run.effectivePitch;
  const level = run.levelPitchPercent;
  if (typeof played !== "number" || !Number.isFinite(played) || played <= 0) return false;
  if (typeof level !== "number" || level <= 0) return false;
  return played * 100 < level * FULL_SPEED_FLOOR;
}
