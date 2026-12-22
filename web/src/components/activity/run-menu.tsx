import {
  ArrowUpRight01Icon,
  Copy01Icon,
  Delete02Icon,
  FolderLibraryIcon,
  PlayIcon,
  SquareLock02Icon,
  SquareUnlock02Icon,
  Upload04Icon,
} from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { ProgressRing } from "@/components/shell/progress-ring";
import type { ActivityRun } from "@/models/activity/activity-model";
import { formatTimeLeft } from "@/models/youtube/upload-text";
import { describeRunUpload } from "@/models/youtube/upload-view";
import {
  uploadPercent,
  uploadSecondsLeft,
  type YouTubeUpload,
} from "@/models/youtube/youtube-model";
import { cn } from "@/shared/lib/cn";
import {
  ContextMenuItem,
  ContextMenuSeparator,
  ContextMenuShortcut,
} from "@/shared/ui/context-menu";
import {
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuShortcut,
} from "@/shared/ui/dropdown-menu";

export interface RunMenuState {
  readOnly: boolean;
  /** Replay of this run is pending or active, which blocks deleting it. */
  replayActive: boolean;
  /** Any replay is pending or active, which blocks starting or rendering another. */
  replayBusy: boolean;
  /** The upload to YouTube, when it is this run's. */
  upload: YouTubeUpload | null;
}

export interface RunMenuHandlers {
  onPlay: (run: ActivityRun) => void;
  onShowRecordings: (run: ActivityRun) => void;
  onRender?: (run: ActivityRun) => void;
  /** Missing when this TUFReplay cannot upload. */
  onUpload?: (run: ActivityRun) => void;
  onCopyVideoLink: (url: string) => void;
  onToggleLock: (run: ActivityRun) => void;
  onDelete: (run: ActivityRun) => void;
}

/** The same run commands for the ⋯ button and the row's right-click menu. */
export function RunMenuItems({
  kind,
  run,
  state,
  handlers,
}: {
  kind: "dropdown" | "context";
  run: ActivityRun;
  state: RunMenuState;
  handlers: RunMenuHandlers;
}) {
  const { t } = useTranslation("activity");
  const { t: replayT } = useTranslation("replay");
  const { t: renderT } = useTranslation("render");
  const Item = kind === "dropdown" ? DropdownMenuItem : ContextMenuItem;
  const Separator = kind === "dropdown" ? DropdownMenuSeparator : ContextMenuSeparator;
  const Shortcut = kind === "dropdown" ? DropdownMenuShortcut : ContextMenuShortcut;
  const hasRecordings = run.hasMicrophoneRecording || run.hasCameraRecording;
  const deleteBlocked = state.readOnly || state.replayActive || run.locked;

  return (
    <>
      <Item
        disabled={state.readOnly || !run.replayPlayable || state.replayBusy}
        onSelect={() => handlers.onPlay(run)}
      >
        <HugeiconsIcon aria-hidden="true" icon={PlayIcon} className="size-4" />
        {t("run.playReplay")}
        <Shortcut>↵</Shortcut>
      </Item>
      <Item disabled={!hasRecordings} onSelect={() => handlers.onShowRecordings(run)}>
        <HugeiconsIcon aria-hidden="true" icon={FolderLibraryIcon} className="size-4" />
        {t("recordings.label")}
      </Item>
      {handlers.onRender ? (
        <Item
          disabled={state.readOnly || Boolean(run.replayUnavailableReason) || state.replayBusy}
          onSelect={() => handlers.onRender?.(run)}
        >
          <RenderSlateIcon />
          {renderT("button")}
        </Item>
      ) : null}
      {handlers.onUpload || run.youTubeVideo ? (
        <UploadItems Item={Item} run={run} state={state} handlers={handlers} />
      ) : null}
      <Separator />
      <Item disabled={state.readOnly} onSelect={() => handlers.onToggleLock(run)}>
        <HugeiconsIcon
          aria-hidden="true"
          icon={run.locked ? SquareUnlock02Icon : SquareLock02Icon}
          className="size-4"
        />
        <MenuLabel hint={run.locked ? null : t("lock.lockHint")}>
          {t(run.locked ? "lock.unlock" : "lock.lock")}
        </MenuLabel>
      </Item>
      <Item
        className="text-destructive data-highlighted:bg-destructive/10 data-highlighted:text-destructive"
        disabled={deleteBlocked}
        onSelect={() => handlers.onDelete(run)}
      >
        <HugeiconsIcon aria-hidden="true" icon={Delete02Icon} className="size-4" />
        <MenuLabel
          hint={
            run.locked
              ? t("lock.deleteBlocked")
              : state.replayActive
                ? t("run.deleteWhileReplaying")
                : null
          }
        >
          {replayT("run.delete")}…
        </MenuLabel>
      </Item>
    </>
  );
}

/** The run's way to YouTube: upload it, follow the upload, or use the video that is there. */
function UploadItems({
  Item,
  run,
  state,
  handlers,
}: {
  Item: typeof DropdownMenuItem | typeof ContextMenuItem;
  run: ActivityRun;
  state: RunMenuState;
  handlers: RunMenuHandlers;
}) {
  const { t } = useTranslation("youtube");
  const { upload } = state;
  const uploadState = describeRunUpload(upload, run.youTubeVideo);
  const video = run.youTubeVideo;
  if (uploadState === "uploaded" && video)
    return (
      <>
        <Item asChild>
          <a href={video.url} target="_blank" rel="noopener noreferrer">
            <HugeiconsIcon aria-hidden="true" icon={ArrowUpRight01Icon} className="size-4" />
            {t("menu.open")}
          </a>
        </Item>
        <Item onSelect={() => handlers.onCopyVideoLink(video.url)}>
          <HugeiconsIcon aria-hidden="true" icon={Copy01Icon} className="size-4" />
          {t("menu.copyLink")}
        </Item>
      </>
    );
  if (upload && (uploadState === "running" || uploadState === "stopped")) {
    const percent = uploadPercent(upload);
    const moving = upload.state === "preparing" || upload.state === "uploading";
    const hint =
      upload.state === "preparing"
        ? t("status.preparing")
        : upload.state === "paused"
          ? t("settings.paused")
          : upload.state === "waiting"
            ? t("settings.offline")
            : uploadState === "stopped"
              ? t("settings.stopped", { percent })
              : [
                  t("status.percent", { percent }),
                  formatTimeLeft(uploadSecondsLeft(upload), t, "leftShort"),
                ]
                  .filter(Boolean)
                  .join(" · ");
    return (
      <Item disabled={state.readOnly} onSelect={() => handlers.onUpload?.(run)}>
        <ProgressRing
          percent={percent}
          strokeWidth={3.4}
          className={cn("-m-px size-[18px]", moving ? "text-primary" : "text-muted-foreground")}
        />
        <MenuLabel hint={hint}>
          {t(uploadState === "running" ? "menu.uploading" : "menu.continue")}
        </MenuLabel>
      </Item>
    );
  }
  const impossible = !run.hasRenderedVideo && Boolean(run.replayUnavailableReason);
  return (
    <Item disabled={state.readOnly || impossible} onSelect={() => handlers.onUpload?.(run)}>
      <HugeiconsIcon aria-hidden="true" icon={Upload04Icon} className="size-4" />
      <MenuLabel
        hint={
          impossible ? t("menu.noVideo") : uploadState === "failed" ? t("menu.lastFailed") : null
        }
      >
        {t("menu.upload")}
      </MenuLabel>
    </Item>
  );
}

function MenuLabel({ hint, children }: { hint: string | null; children: ReactNode }) {
  return (
    <span className="grid min-w-0 gap-0.5">
      <span>{children}</span>
      {hint ? <span className="text-xs text-muted-foreground">{hint}</span> : null}
    </span>
  );
}

function RenderSlateIcon() {
  return (
    <svg
      aria-hidden="true"
      viewBox="0 0 24 24"
      className="size-4"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.8"
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      <path d="m3 10-.7-3.8 17.6-3.3.7 3.9L3 10Z" />
      <path d="m6.7 5.4 2.7 3.4m3.5-4.6 2.7 3.5M3 10h18v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-9Z" />
    </svg>
  );
}
