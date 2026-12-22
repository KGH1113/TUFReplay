import { Link04Icon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import type { MouseEvent } from "react";
import { useTranslation } from "react-i18next";
import { ProgressRing } from "@/components/shell/progress-ring";
import { uploadHomeAttribute } from "@/hooks/youtube/upload-home";
import type { ActivityRun } from "@/models/activity/activity-model";
import { describeRunUpload } from "@/models/youtube/upload-view";
import { uploadPercent, type YouTubeUpload } from "@/models/youtube/youtube-model";
import { cn } from "@/shared/lib/cn";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/shared/ui/tooltip";

const box =
  "grid size-6 shrink-0 place-items-center rounded-md text-muted-foreground transition-colors outline-none hover:bg-foreground/8 hover:text-foreground focus-visible:ring-2 focus-visible:ring-ring";
const stop = (event: MouseEvent) => event.stopPropagation();

/** A run's video on YouTube: a ring while it uploads, and its link afterwards. */
export function RunUploadMark({
  run,
  upload,
  onShowUpload,
}: {
  run: ActivityRun;
  /** The upload, when it is this run's. */
  upload: YouTubeUpload | null;
  onShowUpload: (opener: HTMLElement) => void;
}) {
  const { t } = useTranslation("youtube");
  const state = describeRunUpload(upload, run.youTubeVideo);
  if (upload && (state === "running" || state === "stopped")) {
    const moving = upload.state === "preparing" || upload.state === "uploading";
    const label = `${t(state === "running" ? "menu.uploading" : "status.stopped")}, ${t("status.percent", { percent: uploadPercent(upload) })}`;
    return (
      <button
        type="button"
        data-attempt-control
        {...{ [uploadHomeAttribute]: "" }}
        aria-label={label}
        onClick={(event) => {
          event.stopPropagation();
          onShowUpload(event.currentTarget);
        }}
        onDoubleClick={stop}
        className={box}
      >
        <ProgressRing
          percent={uploadPercent(upload)}
          strokeWidth={3.6}
          className={cn("size-4", moving ? "text-primary" : "text-muted-foreground")}
        />
      </button>
    );
  }
  if (!run.youTubeVideo) return null;
  return (
    <Tooltip>
      <TooltipTrigger asChild>
        <a
          href={run.youTubeVideo.url}
          target="_blank"
          rel="noopener noreferrer"
          data-attempt-control
          aria-label={t("menu.open")}
          onClick={stop}
          onDoubleClick={stop}
          className={box}
        >
          <HugeiconsIcon aria-hidden="true" icon={Link04Icon} size={15} strokeWidth={1.8} />
        </a>
      </TooltipTrigger>
      <TooltipContent side="top">{t("menu.open")}</TooltipContent>
    </Tooltip>
  );
}
