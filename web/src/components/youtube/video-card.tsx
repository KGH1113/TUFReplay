import { useTranslation } from "react-i18next";
import { ChannelPicture } from "@/components/youtube/channel-picture";
import type { VideoDetails, YouTubeChannel } from "@/models/youtube/youtube-model";

/**
 * What will be on YouTube, while its video is still missing: the video's empty place, and under it
 * the title, the channel and the description it will have. As tall as the video with all that
 * comes under it, so the window stays the same when the video arrives.
 */
export function VideoCard({
  missing,
  details,
  channel,
}: {
  /** There was a video, but its file is gone. */
  missing: boolean;
  details: VideoDetails;
  channel: YouTubeChannel | null;
}) {
  const { t } = useTranslation("youtube");
  return (
    <div className="overflow-hidden rounded-xl border border-border bg-foreground/[0.025]">
      <div className="flex aspect-video max-h-[max(10rem,calc(92dvh-var(--below-video)))] w-full flex-col items-center justify-center gap-2.5 bg-foreground/[0.03] text-muted-foreground">
        <svg
          aria-hidden="true"
          viewBox="0 0 24 24"
          className="size-7 opacity-70"
          fill="none"
          stroke="currentColor"
          strokeWidth="1.5"
          strokeLinecap="round"
          strokeLinejoin="round"
        >
          <path d="m3 10-.7-3.8 17.6-3.3.7 3.9L3 10Z" />
          <path d="m6.7 5.4 2.7 3.4m3.5-4.6 2.7 3.5M3 10h18v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-9Z" />
        </svg>
        <p className="text-sm">{t(missing ? "video.missing" : "video.none")}</p>
      </div>
      <div className="flex h-(--under-video) flex-col px-4 pt-3.5 pb-4">
        <p className="line-clamp-2 shrink-0 text-sm leading-snug font-semibold text-balance">
          {details.title}
        </p>
        <div className="mt-2.5 flex shrink-0 items-center gap-2 text-xs text-muted-foreground">
          <ChannelPicture channel={channel} className="size-5" />
          <span className="truncate">{channel?.title ?? t("channel.yours")}</span>
          <span aria-hidden="true">·</span>
          <span className="shrink-0">{t(`details.${details.privacy}`)}</span>
        </div>
        <p className="mt-2.5 min-h-0 overflow-hidden text-xs leading-relaxed whitespace-pre-line text-muted-foreground/80 [mask-image:linear-gradient(to_bottom,black_calc(100%-1.75rem),transparent)]">
          {details.description}
        </p>
      </div>
    </div>
  );
}
