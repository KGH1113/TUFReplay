import { UserCircleIcon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import { useState } from "react";
import type { YouTubeChannel } from "@/models/youtube/youtube-model";
import { cn } from "@/shared/lib/cn";

/** The channel's own picture, or a plain person when there is none to show. */
export function ChannelPicture({
  channel,
  faded = false,
  className,
}: {
  channel: YouTubeChannel | null;
  faded?: boolean;
  className?: string;
}) {
  const url = channel?.avatarUrl ?? null;
  const [failedUrl, setFailedUrl] = useState<string | null>(null);
  const look = cn("shrink-0 rounded-full", faded && "opacity-55 grayscale", className);
  if (!url || url === failedUrl)
    return (
      <HugeiconsIcon
        aria-hidden="true"
        icon={UserCircleIcon}
        strokeWidth={1.6}
        className={cn("text-muted-foreground", look)}
      />
    );
  return (
    <img
      src={url}
      alt=""
      draggable={false}
      referrerPolicy="no-referrer"
      onError={() => setFailedUrl(url)}
      className={cn("object-cover", look)}
    />
  );
}
