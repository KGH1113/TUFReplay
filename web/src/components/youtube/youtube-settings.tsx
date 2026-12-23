import { Loading03Icon, Upload04Icon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import type { TFunction } from "i18next";
import { Popover as PopoverPrimitive } from "radix-ui";
import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { toast } from "sonner";
import { ProgressRing } from "@/components/shell/progress-ring";
import { SidebarSettingButton } from "@/components/shell/sidebar-setting-button";
import { ChannelPicture } from "@/components/youtube/channel-picture";
import { GoogleAccessNote, LinkTerms } from "@/components/youtube/link-terms";
import { uploadHomeAttribute } from "@/hooks/youtube/upload-home";
import type { YouTubeControl } from "@/hooks/youtube/use-youtube";
import { uploadNewsId } from "@/hooks/youtube/use-youtube-uploader";
import type { ConnectionStatus } from "@/models/activity/activity-model";
import { formatTimeLeft } from "@/models/youtube/upload-text";
import { linkProblem, linkProblemNeedsDetails } from "@/models/youtube/upload-view";
import {
  uploadPercent,
  uploadRunning,
  uploadSecondsLeft,
  type YouTubeUpload,
} from "@/models/youtube/youtube-model";
import { ApiError } from "@/shared/errors/api-error";
import { Button } from "@/shared/ui/button";
import { DetailsToggle } from "@/shared/ui/details-toggle";
import { Popover, PopoverContent } from "@/shared/ui/popover";

const createChannelUrl = "https://www.youtube.com/create_channel";

/**
 * The linked channel in the sidebar's settings. While its window is closed, this is also where an
 * upload goes on: a ring around the channel's picture and a word about it.
 */
export function YouTubeSettings({
  connectionStatus,
  youTube,
  newFailure,
  onShowUpload,
}: {
  connectionStatus: ConnectionStatus;
  youTube: YouTubeControl;
  /** An upload that failed, or arrived without its thumbnail, and was not looked at yet. */
  newFailure: YouTubeUpload | null;
  onShowUpload: (opener: HTMLElement | null) => void;
}) {
  const { t } = useTranslation("youtube");
  const { t: commonT } = useTranslation("common");
  const [open, setOpen] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const { link, upload } = youTube;
  const online = connectionStatus === "online";
  const unfinished =
    upload && (uploadRunning(upload) || upload.state === "interrupted") ? upload : null;
  const percent = unfinished ? uploadPercent(unfinished) : null;
  const moving =
    unfinished?.state === "preparing" ||
    unfinished?.state === "uploading" ||
    unfinished?.state === "finishing";
  const summary = online ? settingSummary(youTube, newFailure, t) : null;
  const linkedBefore = link?.status !== "unlinked" && Boolean(link);
  // Over a narrow page the sidebar is a drawer, and this row leaves no room beside itself.
  const beside = !open || window.matchMedia("(min-width: 64rem)").matches;

  // Nobody here can add what such a build lacks.
  if (link?.available === false) return null;

  return (
    <Popover
      open={open}
      onOpenChange={(next) => {
        setOpen(next);
        setConfirming(false);
        // The message would lie over the popover, which says the same.
        if (next) toast.dismiss(uploadNewsId);
      }}
    >
      <PopoverPrimitive.Trigger asChild>
        <SidebarSettingButton
          ref={trigger}
          {...{ [uploadHomeAttribute]: "" }}
          icon={Upload04Icon}
          picture={
            linkedBefore && link?.status !== "linking" ? (
              <span className="relative grid size-6 shrink-0 place-items-center">
                <ChannelPicture
                  channel={link?.channel ?? null}
                  faded={link?.status === "expired" || link?.status === "unlinking"}
                  className={percent === null ? "size-[22px]" : "size-[17px]"}
                />
                {percent === null ? null : (
                  <ProgressRing
                    percent={percent}
                    className={`absolute -inset-px size-[26px] ${moving ? "text-primary" : "text-muted-foreground"}`}
                  />
                )}
              </span>
            ) : undefined
          }
          label={t("name")}
          value={online ? summary?.text : commonT("settings.needsConnection")}
          attention={summary?.attention}
          aria-label={[t("name"), summary?.text].filter(Boolean).join(", ")}
          disabled={!online}
          className="col-span-2"
        />
      </PopoverPrimitive.Trigger>
      <PopoverContent
        side={beside ? "right" : "top"}
        align={beside ? "end" : "start"}
        sideOffset={beside ? 12 : 6}
        className="w-[min(21rem,calc(100vw-2rem))] rounded-xl p-4 break-keep"
        aria-label={t("name")}
        onEscapeKeyDown={(event) => {
          if (!confirming) return;
          event.preventDefault();
          setConfirming(false);
        }}
      >
        <h2 className="text-xs font-medium text-muted-foreground">{t("name")}</h2>
        {!link ? (
          <Unavailable youTube={youTube} />
        ) : confirming && link.status !== "unlinking" ? (
          <ConfirmUnlink
            channelTitle={link.channel?.title ?? null}
            unfinished={unfinished}
            onCancel={() => setConfirming(false)}
            onConfirm={() => {
              setConfirming(false);
              youTube.linkAction.mutate("unlink");
            }}
          />
        ) : link.status === "linked" ||
          link.status === "unlinking" ||
          (link.status === "linking" && link.channel) ? (
          <LinkedChannel
            youTube={youTube}
            unfinished={unfinished ?? newFailure}
            onUnlink={() => setConfirming(true)}
            onShowUpload={() => {
              setOpen(false);
              onShowUpload(trigger.current);
            }}
          />
        ) : (
          <LinkChannel youTube={youTube} onUnlink={() => setConfirming(true)} />
        )}
      </PopoverContent>
    </Popover>
  );
}

function LinkedChannel({
  youTube,
  unfinished,
  onUnlink,
  onShowUpload,
}: {
  youTube: YouTubeControl;
  unfinished: YouTubeUpload | null;
  onUnlink: () => void;
  onShowUpload: () => void;
}) {
  const { t } = useTranslation("youtube");
  const channel = youTube.link?.channel ?? null;
  const unlinking = youTube.link?.status === "unlinking";
  const failed = youTube.linkAction.error && youTube.linkAction.variables === "unlink";
  return (
    <div className="mt-3">
      <div className="flex items-center gap-3">
        <ChannelPicture channel={channel} faded={unlinking} className="size-10" />
        <div className="min-w-0 flex-1">
          <p className="truncate text-sm font-medium">{channel?.title ?? t("channel.unnamed")}</p>
          <p className="truncate text-xs text-muted-foreground">
            {channel ? channel.handle : t("channel.unnamedHint")}
          </p>
        </div>
        <Button size="sm" variant="outline" disabled={unlinking} onClick={onUnlink}>
          {unlinking ? (
            <HugeiconsIcon
              aria-hidden="true"
              icon={Loading03Icon}
              className="size-3.5 animate-spin motion-reduce:animate-none"
            />
          ) : null}
          {t(unlinking ? "settings.unlinking" : "actions.unlink")}
        </Button>
      </div>
      {failed ? (
        <p role="alert" className="mt-3 text-xs leading-relaxed text-destructive">
          {t("settings.unlinkFailed")}
        </p>
      ) : null}
      {unfinished ? (
        <div className="mt-3.5 flex items-center gap-3 border-t border-border/60 pt-3">
          <div className="min-w-0 flex-1">
            <p className="truncate text-sm">{unfinished.levelName}</p>
            <p className="truncate text-xs text-muted-foreground tabular-nums">
              {unfinished.state === "uploading"
                ? [
                    t("status.percent", { percent: uploadPercent(unfinished) }),
                    formatTimeLeft(uploadSecondsLeft(unfinished), t, "leftShort"),
                  ]
                    .filter(Boolean)
                    .join(" · ")
                : uploadSummary(unfinished, t)}
            </p>
          </div>
          <Button size="sm" variant="ghost" onClick={onShowUpload}>
            {t("actions.view")}
          </Button>
        </div>
      ) : null}
      <GoogleAccessNote className="mt-3.5" />
    </div>
  );
}

/** Not linked, waiting for Google, or linked once and in need of a new link. */
function LinkChannel({ youTube, onUnlink }: { youTube: YouTubeControl; onUnlink: () => void }) {
  const { t } = useTranslation("youtube");
  const { link, linkAction } = youTube;
  const waiting = link?.status === "linking";
  const expired = link?.status === "expired";
  const failure = linkAction.error;
  const code = failure
    ? failure instanceof ApiError && failure.code
      ? failure.code
      : "youtube_sign_in_failed"
    : (link?.errorCode ?? null);
  const start = () => linkAction.mutate("startLink");
  return (
    <div className="mt-2">
      <p role={code ? "alert" : undefined} className="min-h-10 text-sm leading-snug text-pretty">
        {waiting
          ? t("steps.link.waiting")
          : code
            ? t(`linkProblems.${linkProblem(code)}`)
            : t(expired ? "settings.expired" : "settings.about")}
      </p>
      {code && link?.message && linkProblemNeedsDetails(code) ? (
        <DetailsToggle label={t("status.details")} className="mt-1">
          <p className="text-xs leading-relaxed break-words text-muted-foreground">
            {link.message}
          </p>
        </DetailsToggle>
      ) : null}
      <div className="mt-3 flex gap-2">
        {waiting ? (
          <>
            <Button className="flex-1" variant="outline" onClick={start}>
              {t("steps.link.openAgain")}
            </Button>
            <Button variant="ghost" onClick={() => linkAction.mutate("cancelLink")}>
              {t("actions.cancel")}
            </Button>
          </>
        ) : code && linkProblem(code) === "channelMissing" ? (
          <>
            <Button className="flex-1" asChild>
              <a href={createChannelUrl} target="_blank" rel="noopener noreferrer">
                {t("actions.createChannel")}
              </a>
            </Button>
            <Button variant="outline" disabled={linkAction.isPending} onClick={start}>
              {t("actions.linkAgain")}
            </Button>
          </>
        ) : (
          <>
            <Button className="flex-1" disabled={linkAction.isPending} onClick={start}>
              {t(code || expired ? "actions.linkAgain" : "actions.link")}
            </Button>
            {expired ? (
              <Button variant="outline" onClick={onUnlink}>
                {t("actions.unlink")}
              </Button>
            ) : null}
          </>
        )}
      </div>
      <LinkTerms className="mt-3.5" />
    </div>
  );
}

function ConfirmUnlink({
  channelTitle,
  unfinished,
  onCancel,
  onConfirm,
}: {
  channelTitle: string | null;
  unfinished: YouTubeUpload | null;
  onCancel: () => void;
  onConfirm: () => void;
}) {
  const { t } = useTranslation("youtube");
  return (
    <div role="alertdialog" aria-label={t("actions.unlink")} className="mt-3">
      <p className="text-sm font-medium">
        {channelTitle
          ? t("settings.confirmTitle", { channel: channelTitle })
          : t("settings.confirmTitleUnnamed")}
      </p>
      <p className="mt-1 text-xs leading-relaxed text-pretty text-muted-foreground">
        {t("settings.confirmAbout")}
        {unfinished ? ` ${t("settings.confirmUpload", { level: unfinished.levelName })}` : ""}
      </p>
      <div className="mt-3.5 flex justify-end gap-2">
        <Button autoFocus size="sm" variant="ghost" onClick={onCancel}>
          {t("actions.cancel")}
        </Button>
        <Button size="sm" variant="destructive" onClick={onConfirm}>
          {t("actions.unlink")}
        </Button>
      </div>
    </div>
  );
}

function Unavailable({ youTube }: { youTube: YouTubeControl }) {
  const { t } = useTranslation("youtube");
  const { t: commonT } = useTranslation("common");
  return (
    <div className="mt-2">
      <p className="text-sm leading-snug">{t("settings.unavailable")}</p>
      <Button
        className="mt-3 w-full"
        variant="outline"
        disabled={youTube.loading}
        onClick={youTube.refresh}
      >
        {commonT("actions.retry")}
      </Button>
    </div>
  );
}

/** One line for the sidebar: the upload while there is one, and otherwise the channel. */
function settingSummary(
  { link, upload }: YouTubeControl,
  newFailure: YouTubeUpload | null,
  t: TFunction<"youtube">,
): { text: string; attention?: boolean } | null {
  if (!link) return null;
  if (link.status === "unlinking") return { text: t("settings.unlinking") };
  if (link.status === "linking") return { text: t("settings.waiting") };
  if (link.status === "unlinked") return { text: t("settings.notLinked") };
  if (link.status === "expired") return { text: t("settings.linkAgain"), attention: true };
  if (upload && (uploadRunning(upload) || upload.state === "interrupted"))
    return { text: uploadSummary(upload, t), attention: upload.state === "interrupted" };
  if (newFailure) return { text: uploadSummary(newFailure, t), attention: true };
  return { text: link.channel?.title ?? t("settings.linked") };
}

function uploadSummary(upload: YouTubeUpload, t: TFunction<"youtube">) {
  const percent = uploadPercent(upload);
  if (upload.state === "paused") return t("settings.paused");
  if (upload.state === "waiting") return t("settings.offline");
  if (upload.state === "finishing") return t("settings.finishing");
  if (upload.state === "completed") return t("settings.thumbnailFailed");
  if (upload.state === "interrupted") return t("settings.stopped", { percent });
  if (upload.state === "failed") return t("settings.failed");
  return t("settings.uploading", { percent });
}
