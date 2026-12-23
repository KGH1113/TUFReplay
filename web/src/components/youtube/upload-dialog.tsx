import { Loading03Icon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import { type CSSProperties, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { RenderVideoPreview } from "@/components/render/render-video-preview";
import { RunSummary } from "@/components/render/run-summary";
import { ChannelPicture } from "@/components/youtube/channel-picture";
import { ImageFramer } from "@/components/youtube/image-framer";
import { LinkTerms } from "@/components/youtube/link-terms";
import { MomentPicker } from "@/components/youtube/moment-picker";
import { ThumbnailField } from "@/components/youtube/thumbnail-field";
import { UploadStatus } from "@/components/youtube/upload-status";
import { UploadSteps } from "@/components/youtube/upload-steps";
import { VideoCard } from "@/components/youtube/video-card";
import { VideoDetailsForm } from "@/components/youtube/video-details-form";
import { useImageDrop } from "@/hooks/youtube/use-image-drop";
import { useThumbnailEditing } from "@/hooks/youtube/use-thumbnail-editing";
import type { YouTubeControl } from "@/hooks/youtube/use-youtube";
import type { YouTubeUploader } from "@/hooks/youtube/use-youtube-uploader";
import { linkProblem, uploadProblem } from "@/models/youtube/upload-view";
import { videoDetailsProblems } from "@/models/youtube/video-details";
import type { YouTubeLink } from "@/models/youtube/youtube-model";
import { ApiError } from "@/shared/errors/api-error";
import { cn } from "@/shared/lib/cn";
import { Button } from "@/shared/ui/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/shared/ui/dialog";

const createChannelUrl = "https://www.youtube.com/create_channel";
const uploadPageUrl = "https://www.youtube.com/upload";
const studioUrl = (videoId: string) => `https://studio.youtube.com/video/${videoId}/edit`;

/** The heights of what is under the video, and of everything but the video's picture. */
const heights = { "--under-video": "12.6875rem", "--below-video": "24.75rem" } as CSSProperties;

/**
 * From a run to its video on YouTube in one window that never changes size: the video and its
 * thumbnail on the left, and on the right first what is missing and then what goes to YouTube.
 */
export function UploadDialog({
  uploader,
  youTube,
  online,
}: {
  uploader: YouTubeUploader;
  youTube: YouTubeControl;
  online: boolean;
}) {
  const { t } = useTranslation("youtube");
  const { view, details, locked, run, fold } = uploader;
  const { link } = youTube;
  const linkFailure = youTube.linkAction.error;
  const linkError = linkFailure
    ? linkFailure instanceof ApiError && linkFailure.code
      ? linkFailure.code
      : "youtube_sign_in_failed"
    : null;
  // Choosing another channel uses the steps too, and what was typed waits behind them.
  const steps = view.kind === "steps";
  const problem = view.kind === "problem" ? uploadProblem(view.code) : null;

  const hasVideo = uploader.videoState === "ready" && uploader.runId !== null;
  const editable = uploader.open && !locked && hasVideo;
  const editor = useThumbnailEditing({
    active: editable,
    thumbnail: uploader.thumbnail,
    onChange: uploader.setThumbnail,
  });
  const { editing } = editor;
  const files = useRef<HTMLInputElement>(null);
  const pickImage = () => files.current?.click();
  /** Where the preview was left, which is where picking a frame starts. */
  const watched = useRef(0);
  const { dropping, dropEvents } = useImageDrop({
    open: uploader.open,
    enabled: editable && !editing,
    onImage: editor.takeImage,
  });
  const summary = run ? (
    <RunSummary run={run} metadata={uploader.metadata ?? undefined} />
  ) : (
    uploader.levelName
  );

  return (
    <Dialog open={uploader.open} onOpenChange={(open) => !open && uploader.close()}>
      <DialogContent
        tabIndex={-1}
        className="flex max-h-[min(92dvh,56rem)] w-[min(60rem,calc(100vw-2rem))] flex-col gap-0 p-0 break-keep max-md:h-[92dvh]"
        style={
          fold
            ? ({
                "--fold-x": `${fold.x}px`,
                "--fold-y": `${fold.y}px`,
                animation: uploader.open
                  ? "upload-unfold 420ms var(--ease-out-quint)"
                  : "upload-fold 420ms cubic-bezier(0.5, 0, 0.2, 1) forwards",
              } as CSSProperties)
            : undefined
        }
        // The window itself takes focus, so no field shows a ring and Enter does nothing yet.
        onOpenAutoFocus={(event) => {
          event.preventDefault();
          if (event.currentTarget instanceof HTMLElement) event.currentTarget.focus();
        }}
        onCloseAutoFocus={(event) => {
          event.preventDefault();
          uploader.restoreFocus();
        }}
        onEscapeKeyDown={(event) => {
          // Esc in a full-screen preview only leaves full screen, and in an editor only the editor.
          if (document.fullscreenElement) event.preventDefault();
          else if (editing) {
            event.preventDefault();
            editor.close();
          }
        }}
        onInteractOutside={(event) => {
          if (editing) event.preventDefault();
        }}
        {...dropEvents}
      >
        <DialogHeader inert={editing !== null} className="shrink-0 gap-1 px-6 pt-6 pb-4">
          <DialogTitle>{t(view.kind === "done" ? "dialog.doneTitle" : "dialog.title")}</DialogTitle>
          <DialogDescription className="truncate">{summary}</DialogDescription>
        </DialogHeader>
        <div
          inert={editing !== null}
          style={heights}
          className="scrollbar-thin min-h-0 flex-1 overflow-x-hidden overflow-y-auto px-6 pb-6"
        >
          <div className="grid gap-x-8 gap-y-5 md:grid-cols-2">
            {/* A white position bar, so the green one below is only ever the upload. */}
            <div className="min-w-0 [&_[data-slot=slider-range]]:bg-foreground/80 [&_[data-slot=slider-thumb]]:border-foreground/50">
              {hasVideo && uploader.runId ? (
                <>
                  <RenderVideoPreview
                    key={uploader.runId}
                    id={uploader.runId}
                    readVideo={youTube.openRenderedVideo}
                    framed
                    held={editing !== null}
                    onTime={(seconds) => {
                      watched.current = seconds;
                    }}
                  />
                  <UploadStatus uploader={uploader} online={online} />
                  <div className="pt-2">
                    <ThumbnailField
                      url={uploader.thumbnailUrl}
                      source={uploader.thumbnail?.source ?? null}
                      sent={locked ? (uploader.sent?.thumbnail ?? null) : null}
                      locked={locked}
                      busy={!online || uploader.pending}
                      unreadable={editor.unreadable}
                      dropping={dropping}
                      arrival={editor.arrival}
                      onPickMoment={() => editor.pickMoment(watched.current)}
                      onPickImage={pickImage}
                      onAdjust={editor.adjust}
                      onRemove={editor.remove}
                      onRetry={uploader.retryThumbnail}
                    />
                  </div>
                </>
              ) : (
                <VideoCard
                  missing={uploader.videoState === "missing"}
                  details={details}
                  channel={link?.channel ?? null}
                />
              )}
            </div>
            <div className={cn("relative min-w-0", steps && "max-md:order-first")}>
              <div className="md:absolute md:inset-0">
                <div
                  key={steps ? "steps" : "details"}
                  className="h-full motion-safe:animate-in motion-safe:duration-300 motion-safe:fade-in-0"
                >
                  {steps ? (
                    <div className="scrollbar-thin h-full md:overflow-y-auto">
                      <UploadSteps
                        link={link}
                        linkError={linkError}
                        video={uploader.video}
                        videoState={uploader.videoState}
                        onOpenGoogle={() => youTube.linkAction.mutate("startLink")}
                      />
                    </div>
                  ) : (
                    <VideoDetailsForm
                      details={details}
                      locked={locked}
                      shownPrivacy={view.kind === "done" ? view.video.privacy : details.privacy}
                      rejected={uploader.changedSince ? null : (problem?.field ?? null)}
                      onChange={uploader.setDetails}
                    />
                  )}
                </div>
              </div>
            </div>
          </div>
        </div>
        <div
          inert={editing !== null}
          className="flex shrink-0 flex-wrap items-center justify-end gap-x-4 gap-y-3 rounded-b-2xl border-t border-border bg-muted/20 px-6 py-4"
        >
          {steps && link && !linkShown(link) ? (
            <LinkTerms className="min-w-0 flex-1 space-y-0 max-lg:hidden" />
          ) : (
            <ChannelSlot
              youTube={youTube}
              changeable={online && !locked && !steps && view.kind !== "busy"}
            />
          )}
          <div className="flex min-h-9 shrink-0 flex-wrap justify-end gap-2">
            <UploadActions
              uploader={uploader}
              youTube={youTube}
              online={online}
              linkError={linkError}
            />
          </div>
        </div>
        <input
          ref={files}
          type="file"
          accept="image/*"
          hidden
          onChange={(event) => {
            const file = event.currentTarget.files?.[0];
            // The same file can be chosen again.
            event.currentTarget.value = "";
            if (file) editor.takeImage(file);
          }}
        />
        {editing?.kind === "moment" && uploader.runId ? (
          <MomentPicker
            runId={uploader.runId}
            readVideo={youTube.openRenderedVideo}
            frameRate={uploader.video?.frameRate ?? null}
            start={editing.seconds}
            about={summary}
            onDone={editor.finish}
            onCancel={editor.close}
            onPickImage={pickImage}
          />
        ) : editing?.kind === "image" ? (
          <ImageFramer
            image={editing.image}
            about={summary}
            onDone={editor.finish}
            onCancel={editor.close}
          />
        ) : null}
      </DialogContent>
    </Dialog>
  );
}

/** True when there is a channel to name, also one that has to be linked again. */
function linkShown(link: YouTubeLink) {
  return (
    link.status === "linked" ||
    link.status === "expired" ||
    (link.status === "linking" && link.channel !== null)
  );
}

/** Where the video goes, always beside the button that sends it. */
function ChannelSlot({ youTube, changeable }: { youTube: YouTubeControl; changeable: boolean }) {
  const { t } = useTranslation("youtube");
  const { link } = youTube;
  if (!link || !linkShown(link)) return null;
  const channel = link.channel;
  const content = (
    <>
      <ChannelPicture channel={channel} faded={link.status === "expired"} className="size-[18px]" />
      <span className="min-w-0 truncate text-sm font-medium">
        {channel?.title ?? t("channel.unnamed")}
      </span>
      <span
        className={cn(
          "min-w-0 truncate text-xs text-muted-foreground",
          !channel && "max-sm:hidden",
        )}
      >
        {channel ? channel.handle : t("channel.unnamedHint")}
      </span>
    </>
  );
  const box = "flex h-8 min-w-0 items-center gap-2 rounded-lg border pr-2.5 pl-2 text-left";
  return (
    <div className="flex min-w-0 flex-1 items-center gap-2.5 max-sm:basis-full">
      <span className="shrink-0 text-xs text-muted-foreground">{t("channel.label")}</span>
      {changeable ? (
        <button
          type="button"
          disabled={youTube.linkAction.isPending}
          onClick={() => youTube.linkAction.mutate("startLink")}
          className={cn(
            box,
            "border-border bg-foreground/[0.03] transition-[background-color,transform] outline-none hover:bg-foreground/[0.07] focus-visible:ring-3 focus-visible:ring-ring/50 active:scale-[0.98] motion-reduce:active:scale-100",
          )}
        >
          {content}
          <span className="shrink-0 pl-1 text-xs font-medium text-primary">
            {t("channel.change")}
          </span>
        </button>
      ) : (
        <span className={cn(box, "border-transparent bg-foreground/[0.04]")}>{content}</span>
      )}
    </div>
  );
}

/** Appears where Upload was, so the second half of a double click must not close the window. */
function BackgroundButton({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation("youtube");
  const [shownAt] = useState(() => performance.now());
  return (
    <Button
      variant="outline"
      onClick={() => {
        if (performance.now() - shownAt > 500) onClose();
      }}
    >
      {t("actions.background")}
    </Button>
  );
}

/** The last button is always the next step. */
function UploadActions({
  uploader,
  youTube,
  online,
  linkError,
}: {
  uploader: YouTubeUploader;
  youTube: YouTubeControl;
  online: boolean;
  linkError: string | null;
}) {
  const { t } = useTranslation("youtube");
  const { view, pending } = uploader;
  const { link, linkAction } = youTube;
  const close = (
    <Button variant="ghost" onClick={uploader.close}>
      {t("actions.close")}
    </Button>
  );
  const cancelUpload = (
    <Button
      variant="ghost"
      // While its thumbnail follows, the video is on YouTube already.
      disabled={
        !online ||
        pending ||
        !uploader.sent ||
        (view.kind === "progress" && uploader.sent.video !== null)
      }
      onClick={uploader.cancel}
    >
      {t("actions.cancelUpload")}
    </Button>
  );
  const startLink = (
    <Button
      disabled={!online || linkAction.isPending}
      onClick={() => linkAction.mutate("startLink")}
    >
      {t(link?.status === "unlinked" && !link.errorCode ? "actions.link" : "actions.linkAgain")}
    </Button>
  );
  const createChannel = (
    <>
      <Button
        variant="outline"
        disabled={!online || linkAction.isPending}
        onClick={() => linkAction.mutate("startLink")}
      >
        {t("actions.linkAgain")}
      </Button>
      <Button asChild>
        <a href={createChannelUrl} target="_blank" rel="noopener noreferrer">
          {t("actions.createChannel")}
        </a>
      </Button>
    </>
  );

  switch (view.kind) {
    case "done":
      return (
        <>
          {close}
          <Button asChild>
            <a
              href={view.privacyChanged ? studioUrl(view.video.videoId) : view.video.url}
              target="_blank"
              rel="noopener noreferrer"
            >
              {t(view.privacyChanged ? "actions.openStudio" : "actions.open")}
            </a>
          </Button>
        </>
      );
    case "progress":
      return (
        <>
          {cancelUpload}
          <BackgroundButton onClose={uploader.close} />
        </>
      );
    case "stopped":
      return (
        <>
          {online ? cancelUpload : close}
          <Button disabled={!online || pending} onClick={uploader.send}>
            {t("actions.continue")}
          </Button>
        </>
      );
    case "steps": {
      if (link?.status === "linking" || link?.status === "unlinking")
        return (
          <>
            {link.status === "linking" ? (
              <Button variant="ghost" onClick={() => linkAction.mutate("cancelLink")}>
                {t("actions.cancel")}
              </Button>
            ) : (
              close
            )}
            <Button disabled>
              <HugeiconsIcon
                aria-hidden="true"
                icon={Loading03Icon}
                className="size-4 animate-spin motion-reduce:animate-none"
              />
              {t(link.status === "linking" ? "actions.waiting" : "settings.unlinking")}
            </Button>
          </>
        );
      if (link?.status !== "linked") {
        const code = linkError ?? link?.errorCode;
        if (code && linkProblem(code) === "channelMissing") return createChannel;
        return (
          <>
            {close}
            {startLink}
          </>
        );
      }
      return (
        <>
          {close}
          {uploader.makeVideo ? (
            <Button disabled={!online} onClick={uploader.makeVideo}>
              {t("actions.makeVideo")}
            </Button>
          ) : null}
        </>
      );
    }
    default: {
      const problem = view.kind === "problem" ? uploadProblem(view.code) : null;
      if (problem?.action === "createChannel") return createChannel;
      if (problem?.action === "link")
        return (
          <>
            {close}
            {startLink}
          </>
        );
      const invalid = Object.keys(videoDetailsProblems(uploader.details)).length > 0;
      const waits = view.kind === "busy" || (problem?.action === "edit" && !uploader.changedSince);
      const send = (
        <Button
          variant={problem?.action === "byHand" ? "outline" : "default"}
          disabled={!online || pending || invalid || waits}
          onClick={uploader.send}
        >
          {t(problem && problem.action !== "edit" ? "actions.retry" : "actions.upload")}
        </Button>
      );
      return (
        <>
          {close}
          {send}
          {problem?.action === "byHand" ? (
            <Button asChild>
              <a
                href={uploadPageUrl}
                target="_blank"
                rel="noopener noreferrer"
                onClick={uploader.revealVideo}
              >
                {t("actions.byHand")}
              </a>
            </Button>
          ) : null}
        </>
      );
    }
  }
}
