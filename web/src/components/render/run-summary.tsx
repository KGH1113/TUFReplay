import { useTranslation } from "react-i18next";
import type { ActivityRun, LevelMetadata } from "@/models/activity/activity-model";
import { describeLevel } from "@/models/activity/level-description";
import { runEndPercent, runOutcome, runStartPercent } from "@/models/activity/run-progress";
import { formatXAccuracy } from "@/models/activity/x-accuracy";
import { describeFolder } from "@/models/render/render-choices";

/**
 * What is being made: the level, the file chosen in place of the recorded one, how far the run
 * got and its accuracy.
 */
export function RunSummary({
  run,
  metadata,
  levelPath,
}: {
  run: ActivityRun;
  metadata?: LevelMetadata;
  levelPath?: string;
}) {
  const { t, i18n } = useTranslation("render");
  const { t: activityT } = useTranslation("activity");
  const locale = i18n.resolvedLanguage ?? "en";
  const start = runStartPercent(run);
  const end = runEndPercent(run);
  const parts = [
    metadata ? describeLevel(metadata, activityT).name : null,
    levelPath ? describeFolder(levelPath).name : null,
    runOutcome(run) === "clear"
      ? t("summary.clear")
      : start > 0
        ? t("summary.range", { start, end })
        : t("summary.reached", { end }),
    run.xAccuracy === null ? null : formatXAccuracy(run.xAccuracy, locale),
  ];
  return <>{parts.filter(Boolean).join(" · ")}</>;
}
