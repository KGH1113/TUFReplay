import { Alert02Icon, Copy01Icon, Folder01Icon, Tick02Icon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import { type ReactNode, useState } from "react";
import { useTranslation } from "react-i18next";
import type { YouTubeUploader } from "@/hooks/youtube/use-youtube-uploader";
import { formatFileSize } from "@/models/activity/file-size";
import { formatQuotaReset, formatTimeLeft, megabytes } from "@/models/youtube/upload-text";
import { type StopReason, uploadProblem } from "@/models/youtube/upload-view";
import {
  uploadPercent,
  uploadSecondsLeft,
  type YouTubeUpload,
  type YouTubeVideo,
} from "@/models/youtube/youtube-model";
import { cn } from "@/shared/lib/cn";
import { Button } from "@/shared/ui/button";
import { Progress } from "@/shared/ui/progress";

/**
 * The lines under the video, the only part of the window that changes while uploading: the file,
 * then its progress, then its link, or what went wrong. Always the same height.
 */
export function UploadStatus({ uploader, online }: { uploader: YouTubeUploader; online: boolean }) {
  const { t } = useTranslation("youtube");
  const { view } = uploader;
  return (
    <div className="flex h-[5.75rem] flex-col pt-3.5 md:h-[5.25rem]">
      {view.kind === "done" ? (
        <VideoLink
          video={view.video}
          wanted={view.privacyChanged ? (uploader.sent?.details.privacy ?? null) : null}
          copied={uploader.copied}
          onCopy={() => void uploader.copy(view.video.url)}
        />
      ) : view.kind === "progress" ? (
        <UploadProgress upload={view.upload} />
      ) : view.kind === "stopped" ? (
        <UploadProgress upload={view.upload} stopped={view.reason} online={online} />
      ) : view.kind === "problem" ? (
        <ProblemText key={view.code} code={view.code} detail={uploader.sent?.message ?? null} />
      ) : view.kind === "busy" ? (
        <StatusText
          title={t("status.busy", {
            level: view.upload.levelName,
            percent: uploadPercent(view.upload),
          })}
          about={t("status.busyAbout")}
        />
      ) : view.kind === "cancelled" ? (
        <StatusText title={t("status.cancelled")} about={t("status.cancelledAbout")} />
      ) : (
        <VideoFile uploader={uploader} />
      )}
    </div>
  );
}

function VideoFile({ uploader }: { uploader: YouTubeUploader }) {
  const { t, i18n } = useTranslation("youtube");
  const { video, makeVideo } = uploader;
  if (!video) return null;
  const locale = i18n.resolvedLanguage ?? "en";
  const made = new Date(video.renderedAtUtc);
  const about = [
    `${video.width} × ${video.height}`,
    formatFileSize(video.sizeBytes, locale),
    Number.isNaN(made.getTime())
      ? null
      : t("video.madeAt", {
          time: made.toLocaleString(locale, { dateStyle: "medium", timeStyle: "short" }),
        }),
  ];
  return (
    <>
      <div className="flex h-6 items-center gap-2">
        <HugeiconsIcon
          aria-hidden="true"
          icon={Folder01Icon}
          size={15}
          className="shrink-0 text-muted-foreground"
        />
        <p className="min-w-0 truncate text-sm font-medium" title={video.directory}>
          {video.fileName}
        </p>
        {makeVideo ? (
          <Button
            type="button"
            size="xs"
            variant="ghost"
            className="-mr-2 ml-auto text-muted-foreground hover:text-foreground"
            onClick={makeVideo}
          >
            {t("video.makeAgain")}
          </Button>
        ) : null}
      </div>
      <p className="mt-1.5 truncate text-xs text-muted-foreground tabular-nums">
        {uploader.uploadedBefore ? t("video.again") : about.filter(Boolean).join(" · ")}
      </p>
    </>
  );
}

function UploadProgress({
  upload,
  stopped,
  online = true,
}: {
  upload: YouTubeUpload | null;
  stopped?: StopReason;
  online?: boolean;
}) {
  const { t, i18n } = useTranslation("youtube");
  const locale = i18n.resolvedLanguage ?? "en";
  const percent = upload ? uploadPercent(upload) : 0;
  const state = stopped ? "stopped" : (upload?.state ?? "preparing");
  const moving = state === "uploading" || state === "preparing" || state === "finishing";
  const about = stopped
    ? t(`status.${stopped === "gameClosed" && !online ? "gameClosedOffline" : stopped}`)
    : state === "paused"
      ? t("status.pausedAbout")
      : state === "waiting"
        ? t("status.waitingAbout")
        : state === "preparing"
          ? t("status.preparingAbout")
          : state === "finishing"
            ? t("status.finishingAbout")
            : null;
  return (
    <>
      <div className="flex h-5 items-baseline justify-between gap-3 text-sm font-medium">
        <p role="status" className={cn("truncate", stopped && "text-warning")}>
          {t(`status.${state as RunningState}`)}
        </p>
        {percent > 0 && state !== "finishing" ? (
          <span className="shrink-0 tabular-nums">{t("status.percent", { percent })}</span>
        ) : null}
      </div>
      <Progress
        aria-label={t("status.uploading")}
        // Before the first byte left there is nothing to measure.
        value={state === "preparing" && percent === 0 ? null : percent}
        className={cn(
          "mt-2.5 h-2 shrink-0 [&>*]:duration-300",
          !moving && "[&>*]:bg-muted-foreground/55",
        )}
      />
      <div className="mt-2 flex items-baseline justify-between gap-3 text-xs text-muted-foreground tabular-nums">
        {about ? (
          <p>{about}</p>
        ) : upload ? (
          <>
            <p>
              {t("status.bytes", {
                sent: megabytes(upload.uploadedBytes, locale),
                total: megabytes(upload.totalBytes, locale),
              })}
            </p>
            <p className="shrink-0">{formatTimeLeft(uploadSecondsLeft(upload), t)}</p>
          </>
        ) : null}
      </div>
    </>
  );
}

type RunningState = "stopped" | "preparing" | "uploading" | "paused" | "waiting" | "finishing";

/** The link takes the progress bar's place. */
function VideoLink({
  video,
  wanted,
  copied,
  onCopy,
}: {
  video: YouTubeVideo;
  /** Who should have been able to watch, when YouTube decided otherwise. */
  wanted: YouTubeVideo["privacy"] | null;
  copied: boolean;
  onCopy: () => void;
}) {
  const { t } = useTranslation("youtube");
  const privacy = t(`details.${video.privacy}`);
  return (
    <>
      <div className="flex h-10 shrink-0 items-center gap-2 rounded-lg border border-primary/25 bg-primary/[0.07] pr-1 pl-3 motion-safe:animate-[upload-link-in_420ms_var(--ease-out-quint)]">
        <span className="min-w-0 flex-1 truncate text-sm font-medium select-all">
          {video.url.replace(/^https:\/\//, "")}
        </span>
        <Button type="button" size="sm" variant="ghost" className="min-w-24" onClick={onCopy}>
          <HugeiconsIcon
            aria-hidden="true"
            icon={copied ? Tick02Icon : Copy01Icon}
            className="size-4"
          />
          {t(copied ? "status.copied" : "status.copyLink")}
        </Button>
      </div>
      <p
        role="status"
        className={cn(
          "mt-2 text-xs leading-snug",
          wanted ? "text-warning" : "text-muted-foreground",
        )}
      >
        {wanted
          ? t("status.privacyChanged", { applied: privacy, wanted: t(`details.${wanted}`) })
          : t("status.done", { privacy })}
      </p>
    </>
  );
}

function ProblemText({ code, detail }: { code: string; detail: string | null }) {
  const { t, i18n } = useTranslation("youtube");
  const { text } = uploadProblem(code);
  // Read once, so the time does not turn into tomorrow's while the window is open.
  const [reset] = useState(() => formatQuotaReset(t, i18n.resolvedLanguage ?? "en"));
  const about = t(`problems.${text}.about`, { time: reset });
  const [technical, setTechnical] = useState(false);
  return (
    <StatusText
      problem
      title={t(`problems.${text}.title`)}
      about={technical ? detail : about}
      action={
        detail ? (
          <Button
            type="button"
            size="xs"
            variant="ghost"
            aria-pressed={technical}
            className="-mr-2 ml-auto text-muted-foreground hover:text-foreground aria-pressed:bg-muted/60"
            onClick={() => setTechnical((shown) => !shown)}
          >
            {t("status.details")}
          </Button>
        ) : null
      }
    />
  );
}

function StatusText({
  title,
  about,
  problem = false,
  action,
}: {
  title: string;
  about: ReactNode;
  problem?: boolean;
  action?: ReactNode;
}) {
  return (
    <div role={problem ? "alert" : "status"} className="flex min-h-0 flex-1 gap-2.5">
      {problem ? (
        <HugeiconsIcon
          aria-hidden="true"
          icon={Alert02Icon}
          size={16}
          strokeWidth={2}
          className="mt-0.5 shrink-0 text-warning"
        />
      ) : null}
      <div className="flex min-w-0 flex-1 flex-col">
        <div className="flex h-5 items-center gap-3">
          <p className="truncate text-sm font-medium">{title}</p>
          {action}
        </div>
        <p className="scrollbar-thin mt-1 min-h-0 overflow-y-auto text-xs leading-relaxed text-pretty break-words text-muted-foreground">
          {about}
        </p>
      </div>
    </div>
  );
}
