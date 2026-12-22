import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { SetupStep } from "@/components/shell/setup-step";
import { LinkTerms } from "@/components/youtube/link-terms";
import { formatFileSize } from "@/models/activity/file-size";
import {
  linkProblem,
  linkProblemNeedsDetails,
  uploadSteps,
  type VideoState,
} from "@/models/youtube/upload-view";
import type { RenderedVideo, YouTubeLink } from "@/models/youtube/youtube-model";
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
  return (
    <div className="flex min-h-full flex-col">
      <ol aria-label={t("steps.label")}>
        <SetupStep index={1} state={linkStep} title={t("steps.link.title")}>
          <StepText>
            <LinkText link={link} code={code} onOpenGoogle={onOpenGoogle} />
          </StepText>
        </SetupStep>
        <SetupStep index={2} state={videoStep} title={t("steps.video.title")}>
          <StepText>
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
          </StepText>
        </SetupStep>
        <SetupStep index={3} state={detailsStep} title={t("steps.details.title")} last>
          <StepText>{t("steps.details.about")}</StepText>
        </SetupStep>
      </ol>
      {/* Under the steps, so opening it moves none of them. */}
      {linkStep === "attention" && link?.message && code && linkProblemNeedsDetails(code) ? (
        <DetailsToggle label={t("status.details")} className="pt-1 pl-[2.625rem]">
          <p className="text-xs leading-relaxed break-words text-muted-foreground">
            {link.message}
          </p>
        </DetailsToggle>
      ) : null}
      {link?.status === "linked" ? null : <LinkTerms className="mt-auto pt-3" />}
    </div>
  );
}

/** Two lines are always kept, so another sentence never moves the steps below. */
function StepText({ children }: { children: ReactNode }) {
  return <p className="min-h-[3.25em] text-pretty break-words">{children}</p>;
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
