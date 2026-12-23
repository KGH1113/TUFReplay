import {
  Alert02Icon,
  ArrowUpRight01Icon,
  Image01Icon,
  Loading03Icon,
  PencilEdit02Icon,
  Tick02Icon,
} from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import { type ReactNode, useLayoutEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { type ThumbnailSource, thumbnailProblem } from "@/models/youtube/thumbnail";
import { formatQuotaReset } from "@/models/youtube/upload-text";
import { formatMoment } from "@/models/youtube/video-timeline";
import type { YouTubeThumbnail } from "@/models/youtube/youtube-model";
import { cn } from "@/shared/lib/cn";
import { Button } from "@/shared/ui/button";

const verifyUrl = "https://www.youtube.com/verify";

/**
 * The picture people see before they play the video, on one line under it: what it is now and the
 * two ways to choose it. Once the video has left, the same line tells what became of it.
 */
export function ThumbnailField({
  url,
  source,
  sent,
  locked,
  busy,
  unreadable,
  dropping,
  arrival,
  onPickMoment,
  onPickImage,
  onAdjust,
  onRemove,
  onRetry,
}: {
  url: string | null;
  /** Null for a thumbnail this page only knows from the game. */
  source: ThumbnailSource | null;
  /** The thumbnail of an upload, from when it started. */
  sent: YouTubeThumbnail | null;
  locked: boolean;
  /** Nothing can be sent right now. */
  busy: boolean;
  unreadable: boolean;
  /** An image is held over the window. */
  dropping: boolean;
  /** Where the picture was on screen before it came here. */
  arrival: DOMRect | null;
  onPickMoment: () => void;
  onPickImage: () => void;
  onAdjust: () => void;
  onRemove: () => void;
  onRetry: () => void;
}) {
  const { t, i18n } = useTranslation("youtube");
  // Read once, so the time does not turn into tomorrow's while the window is open.
  const [reset] = useState(() => formatQuotaReset(t, i18n.resolvedLanguage ?? "en"));
  const problem = sent?.state === "failed" ? thumbnailProblem(sent.errorCode) : null;
  const about = dropping
    ? t("thumbnail.drop")
    : unreadable
      ? t("thumbnail.unreadable")
      : !url
        ? t("thumbnail.automatic")
        : source?.kind === "moment"
          ? t("thumbnail.moment", { time: formatMoment(source.seconds) })
          : (source?.name ?? null);

  return (
    <section aria-label={t("thumbnail.label")} className="@container">
      <div className="flex min-h-[3.9375rem] items-center gap-3.5 @max-[24rem]:gap-2.5">
        <Picture
          url={url}
          arrival={arrival}
          dropping={dropping}
          failed={problem !== null}
          onAdjust={locked || !source ? null : onAdjust}
        />
        <div className="min-w-0 flex-1">
          {problem ? (
            <Line>
              <HugeiconsIcon
                aria-hidden="true"
                icon={Alert02Icon}
                size={14}
                strokeWidth={2}
                className="shrink-0 text-warning"
              />
              <p role="alert" title={sent?.message ?? undefined} className="truncate text-xs">
                {t(`thumbnail.problems.${problem}`, { time: reset })}
              </p>
            </Line>
          ) : (
            <Line>
              <span className="shrink-0 text-sm font-medium">{t("thumbnail.label")}</span>
              {about ? (
                <span
                  role="status"
                  className={cn(
                    "min-w-0 truncate text-xs text-muted-foreground",
                    dropping && "text-primary",
                    unreadable && !dropping && "text-warning",
                  )}
                >
                  {about}
                </span>
              ) : null}
              {url && !locked ? (
                <Button
                  type="button"
                  size="xs"
                  variant="ghost"
                  className="-mr-2 ml-auto text-muted-foreground hover:text-foreground"
                  onClick={onRemove}
                >
                  {t("thumbnail.remove")}
                </Button>
              ) : null}
            </Line>
          )}
          <div className="mt-1.5 flex min-h-8 flex-wrap items-center gap-2 @max-[24rem]:gap-1.5 [&>[data-slot=button]]:@max-[24rem]:px-2 [&>[data-slot=button]]:@max-[24rem]:text-xs">
            {problem ? (
              <>
                {problem === "verify" ? (
                  <Button size="sm" variant="outline" asChild>
                    <a href={verifyUrl} target="_blank" rel="noopener noreferrer">
                      {t("thumbnail.verify")}
                      <HugeiconsIcon
                        aria-hidden="true"
                        icon={ArrowUpRight01Icon}
                        className="size-3.5"
                      />
                    </a>
                  </Button>
                ) : null}
                <Button size="sm" variant="outline" disabled={busy} onClick={onRetry}>
                  {t("thumbnail.retry")}
                </Button>
              </>
            ) : locked ? (
              <SentState state={sent?.state ?? null} />
            ) : (
              <>
                <Button type="button" size="sm" variant="outline" onClick={onPickMoment}>
                  {t("thumbnail.pickMoment")}
                </Button>
                <Button type="button" size="sm" variant="outline" onClick={onPickImage}>
                  {t("thumbnail.pickImage")}
                </Button>
              </>
            )}
          </div>
        </div>
      </div>
    </section>
  );
}

function Line({ children }: { children: ReactNode }) {
  return <div className="flex h-6 min-w-0 items-center gap-2">{children}</div>;
}

/** Only for a thumbnail that was chosen: YouTube's own pick needs no words. */
function SentState({ state }: { state: YouTubeThumbnail["state"] | null }) {
  const { t } = useTranslation("youtube");
  if (!state || state === "failed") return null;
  return (
    <p
      role="status"
      className="flex min-w-0 items-center gap-1.5 truncate text-xs text-muted-foreground"
    >
      {state === "sending" ? (
        <HugeiconsIcon
          aria-hidden="true"
          icon={Loading03Icon}
          className="size-3.5 shrink-0 animate-spin motion-reduce:animate-none"
        />
      ) : state === "set" ? (
        <HugeiconsIcon
          aria-hidden="true"
          icon={Tick02Icon}
          strokeWidth={2.25}
          className="size-3.5 shrink-0 text-primary"
        />
      ) : null}
      {t(`thumbnail.${state}`)}
    </p>
  );
}

/** The thumbnail as people see it in a list. A new one comes in from where it was made. */
function Picture({
  url,
  arrival,
  dropping,
  failed,
  onAdjust,
}: {
  url: string | null;
  arrival: DOMRect | null;
  dropping: boolean;
  failed: boolean;
  /** Missing when it can no longer change. */
  onAdjust: (() => void) | null;
}) {
  const { t } = useTranslation("youtube");
  const frame = useRef<HTMLDivElement>(null);

  useLayoutEffect(() => {
    const element = frame.current;
    if (!url || !arrival || !element) return;
    if (window.matchMedia("(prefers-reduced-motion: reduce)").matches) return;
    const box = element.getBoundingClientRect();
    const scale = arrival.width / box.width;
    const flight = element.animate(
      [
        {
          transform: `translate(${arrival.left - box.left}px, ${arrival.top - box.top}px) scale(${scale})`,
          borderRadius: `${12 / scale}px`,
        },
        { transform: "none", borderRadius: "8px" },
      ],
      { duration: 460, easing: "cubic-bezier(0.22, 1, 0.36, 1)" },
    );
    return () => flight.cancel();
  }, [url, arrival]);

  const content = url ? (
    <img src={url} alt="" draggable={false} className="size-full object-cover" />
  ) : (
    <HugeiconsIcon
      aria-hidden="true"
      icon={Image01Icon}
      strokeWidth={1.5}
      className="m-auto size-5 text-muted-foreground/70"
    />
  );
  return (
    <div
      ref={frame}
      className={cn(
        "relative z-10 flex aspect-video w-28 shrink-0 origin-top-left overflow-hidden rounded-lg bg-foreground/[0.04] ring-1 ring-border transition-shadow duration-150 @max-[24rem]:w-24",
        dropping && "ring-2 ring-primary",
        failed && "opacity-60",
      )}
    >
      {url && onAdjust ? (
        <button
          type="button"
          aria-label={t("thumbnail.adjust")}
          onClick={onAdjust}
          className="group size-full outline-none"
        >
          {content}
          <span className="absolute inset-0 grid place-items-center rounded-lg bg-black/45 text-white opacity-0 transition-opacity duration-150 group-hover:opacity-100 group-focus-visible:opacity-100 group-focus-visible:ring-3 group-focus-visible:ring-ring/60 group-focus-visible:ring-inset">
            <HugeiconsIcon aria-hidden="true" icon={PencilEdit02Icon} className="size-[18px]" />
          </span>
        </button>
      ) : (
        content
      )}
    </div>
  );
}
