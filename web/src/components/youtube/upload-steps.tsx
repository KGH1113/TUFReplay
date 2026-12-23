import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { StepMarker } from "@/components/shell/setup-step";
import { LinkTerms } from "@/components/youtube/link-terms";
import { formatFileSize } from "@/models/activity/file-size";
import type { SetupStepState } from "@/models/downloads/orbit-render-setup";
import {
  linkProblem,
  linkProblemNeedsDetails,
  uploadSteps,
  type VideoState,
} from "@/models/youtube/upload-view";
import type { RenderedVideo, YouTubeLink } from "@/models/youtube/youtube-model";
import { cn } from "@/shared/lib/cn";
import { Button } from "@/shared/ui/button";
import { DetailsToggle } from "@/shared/ui/details-toggle";

/** What is still missing before a video can go up, in the same three steps every time. */
export function UploadSteps({
  link,
  linkError,
  video,
  videoState,
  onOpenGoogle,
}: {
  link: YouTubeLink | null;
  /** The game refused to start linking, which the link itself does not know about. */
  linkError: string | null;
  video: RenderedVideo | null;
  videoState: VideoState;
  onOpenGoogle: () => void;
}) {
  const { t, i18n } = useTranslation("youtube");
  const code = linkError ?? link?.errorCode ?? null;
  const [linkStep, videoStep, detailsStep] = uploadSteps(
    link && { status: link.status, errorCode: code },
    videoState,
  );
  const detail = linkStep === "attention" && code && linkProblemNeedsDetails(code);
  return (
    <div className="flex min-h-full flex-col gap-4">
      <ol aria-label={t("steps.label")} className="grid flex-1 auto-rows-fr gap-2.5">
        <Step index={1} state={linkStep} title={t("steps.link.title")}>
          <LinkText link={link} code={code} onOpenGoogle={onOpenGoogle} />
          {detail && link?.message ? (
            <DetailsToggle label={t("status.details")} className="pt-1">
              <p className="break-words">{link.message}</p>
            </DetailsToggle>
          ) : null}
        </Step>
        <Step index={2} state={videoStep} title={t("steps.video.title")}>
          {videoState === "missing"
            ? t("steps.video.missing")
            : videoState === "none"
              ? t("steps.video.about")
              : video
                ? t("steps.video.done", {
                    file: video.fileName,
                    size: formatFileSize(video.sizeBytes, i18n.language),
                  })
                : t("steps.video.ready")}
        </Step>
        <Step index={3} state={detailsStep} title={t("steps.details.title")}>
          {t("steps.details.about")}
        </Step>
      </ol>
      {/* In a wide window these stand beside the button that links. */}
      {link?.status === "linked" ? null : <LinkTerms className="lg:hidden" />}
    </div>
  );
}

/** A third of the column each, so the steps reach as far down as the video beside them. */
function Step({
  index,
  state,
  title,
  children,
}: {
  index: number;
  state: SetupStepState;
  title: string;
  children: ReactNode;
}) {
  const { t } = useTranslation("downloads");
  const here = state === "current" || state === "working";
  return (
    <li
      aria-current={state === "upcoming" || state === "done" ? undefined : "step"}
      className={cn(
        "flex min-h-24 items-center gap-4 rounded-xl border border-border px-5 py-3 transition-colors duration-300",
        state === "upcoming" ? "bg-transparent" : "bg-foreground/[0.025]",
        here && "border-primary/35 bg-primary/[0.06]",
        state === "attention" && "border-destructive/35 bg-destructive/[0.06]",
      )}
    >
      <StepMarker index={index} state={state} className="size-9 text-sm" />
      <div className="min-w-0 flex-1">
        <p
          className={cn(
            "text-base font-semibold transition-colors duration-300",
            state === "upcoming" && "text-muted-foreground",
          )}
        >
          {title}
          <span className="sr-only"> · {t(`setup.state.${state}`)}</span>
        </p>
        <div
          className={cn(
            "mt-0.5 text-[13px] leading-relaxed text-pretty break-words text-muted-foreground",
            state === "upcoming" && "text-muted-foreground/80",
          )}
        >
          {children}
        </div>
      </div>
    </li>
  );
}

function LinkText({
  link,
  code,
  onOpenGoogle,
}: {
  link: YouTubeLink | null;
  code: string | null;
  onOpenGoogle: () => void;
}) {
  const { t } = useTranslation("youtube");
  const channel = link?.channel?.title;
  if (link?.status === "linked")
    return channel ? t("steps.link.done", { channel }) : t("steps.link.doneUnnamed");
  if (link?.status === "unlinking") return t("steps.link.unlinking");
  if (link?.status === "linking")
    return (
      <>
        {channel ? t("steps.link.switching", { channel }) : t("steps.link.waiting")}{" "}
        <Button type="button" variant="link" className="h-auto p-0 text-xs" onClick={onOpenGoogle}>
          {t("steps.link.openAgain")}
        </Button>
      </>
    );
  if (code) return t(`linkProblems.${linkProblem(code)}`);
  return t(link?.status === "expired" ? "steps.link.expired" : "steps.link.about");
}
