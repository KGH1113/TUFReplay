import { type KeyboardEvent, useLayoutEffect, useMemo, useRef } from "react";
import { useTranslation } from "react-i18next";
import { useFilmstrip } from "@/hooks/youtube/use-filmstrip";
import { useTimelineView } from "@/hooks/youtube/use-timeline-view";
import {
  formatMoment,
  nearest,
  stripMoments,
  timelineTicks,
} from "@/models/youtube/video-timeline";
import { cn } from "@/shared/lib/cn";

/** Room for the playhead's handle at both ends. */
const inset = 10;
const tile = { width: 96, height: 54 };

/**
 * The video as a strip of its own pictures under a ruler, with a playhead to drag. Zooming in keeps
 * the playhead where it is, and pinching keeps what is under the pointer.
 */
export function VideoTimeline({
  url,
  duration,
  seconds,
  playing,
  zoom,
  onZoom,
  onSeek,
  onStep,
  onToggle,
  onConfirm,
}: {
  url: string;
  /** 0 until the video is there. */
  duration: number;
  seconds: number;
  playing: boolean;
  zoom: number;
  onZoom: (zoom: number) => void;
  onSeek: (seconds: number) => void;
  /** Whole frames, forward or back. */
  onStep: (frames: number) => void;
  onToggle: () => void;
  onConfirm: () => void;
}) {
  const { t } = useTranslation("youtube");
  const view = useTimelineView({ duration, seconds, playing, zoom, inset, onZoom, onSeek });
  const { from, width, track, xOf, scrubbing } = view;
  const ready = duration > 0;

  const tiles = useMemo(
    () =>
      stripMoments({
        duration,
        contentWidth: track,
        tileWidth: tile.width,
        from: from - inset,
        width,
      }),
    [duration, track, from, width],
  );
  const pixels = Math.min(2, window.devicePixelRatio);
  const pictures = useFilmstrip({
    url: ready ? url : null,
    moments: useMemo(() => tiles.map((place) => place.seconds), [tiles]),
    width: Math.round(tile.width * pixels),
    height: Math.round(tile.height * pixels),
    held: scrubbing || playing,
  });
  // Right after zooming in, a picture from nearby stands in until the right one has arrived.
  const collected = useMemo(() => [...pictures.keys()].sort((a, b) => a - b), [pictures]);
  const nearby = zoom > 1 && width > 0 ? ((tile.width / width) * duration) / 2 : 0;
  const pictureAt = (moment: number) => {
    const near = pictures.has(moment) ? moment : nearest(collected, moment);
    return near !== null && Math.abs(near - moment) <= nearby ? pictures.get(near) : undefined;
  };

  const pixelsPerSecond = track / duration || 1;
  const { step, ticks } = timelineTicks({
    duration,
    pixelsPerSecond,
    from: Math.max(0, (from - inset) / pixelsPerSecond),
    to: (from + width) / pixelsPerSecond,
  });

  const onKeyDown = (event: KeyboardEvent) => {
    const frames = event.shiftKey ? 10 : 1;
    const actions: Record<string, () => void> = {
      ArrowLeft: () => onStep(-frames),
      ArrowDown: () => onStep(-frames),
      ArrowRight: () => onStep(frames),
      ArrowUp: () => onStep(frames),
      PageDown: () => onSeek(seconds - 5),
      PageUp: () => onSeek(seconds + 5),
      Home: () => onSeek(0),
      End: () => onSeek(duration),
      " ": onToggle,
      Enter: onConfirm,
    };
    const action = actions[event.key];
    if (!ready || !action || event.altKey || event.ctrlKey || event.metaKey) return;
    event.preventDefault();
    action();
  };

  return (
    <div
      ref={view.ref}
      {...view.events}
      data-editor-focus
      role="slider"
      tabIndex={0}
      aria-label={t("thumbnail.timeline")}
      aria-valuemin={0}
      aria-valuemax={Math.round(duration * 100) / 100}
      aria-valuenow={Math.round(seconds * 100) / 100}
      aria-valuetext={`${formatMoment(seconds, true)} / ${formatMoment(duration)}`}
      aria-disabled={!ready}
      onKeyDown={onKeyDown}
      className={cn(
        "scrollbar-thin relative touch-none overflow-x-auto overflow-y-hidden rounded-xl border border-border bg-foreground/[0.03] outline-none select-none focus-visible:border-ring focus-visible:ring-3 focus-visible:ring-ring/40",
        scrubbing ? "cursor-grabbing" : "cursor-pointer",
        !ready && "pointer-events-none",
      )}
    >
      <div className="relative h-[5.75rem]" style={{ width: track + inset * 2 || "100%" }}>
        <div aria-hidden="true" className="absolute inset-x-0 top-0 h-6">
          {ready
            ? ticks.map((moment) => (
                <span
                  key={moment}
                  className="absolute top-0 flex h-6 -translate-x-1/2 items-center text-[10px] text-muted-foreground tabular-nums"
                  // The first one makes room for the playhead's handle.
                  style={{ left: moment === 0 ? inset * 3 : xOf(moment) }}
                >
                  {formatMoment(moment, step < 1)}
                </span>
              ))
            : null}
        </div>
        <div
          aria-hidden="true"
          className="absolute top-6 h-[3.375rem] overflow-hidden rounded-md bg-foreground/[0.06]"
          style={{ left: inset, width: track || `calc(100% - ${inset * 2}px)` }}
        >
          {tiles.map((place) => (
            <StripPicture key={place.x} x={place.x} picture={pictureAt(place.seconds)} />
          ))}
        </div>
        {ready ? (
          <div
            aria-hidden="true"
            data-playhead
            className="pointer-events-none absolute top-0 bottom-3 w-0.5 -translate-x-1/2 rounded-full bg-primary shadow-[0_0_0_1px_oklch(0_0_0/35%)]"
            style={{ left: xOf(seconds) }}
          >
            <span
              className={cn(
                "absolute top-1 left-1/2 h-4 w-3 -translate-x-1/2 rounded-t-[3px] rounded-b-[6px] bg-primary shadow-[0_1px_4px_oklch(0_0_0/45%)] transition-transform duration-150 motion-reduce:transition-none",
                scrubbing && "scale-115",
              )}
            />
          </div>
        ) : null}
      </div>
    </div>
  );
}

/** One place in the strip. Empty until the video has a picture near it. */
function StripPicture({ x, picture }: { x: number; picture: HTMLCanvasElement | undefined }) {
  const canvas = useRef<HTMLCanvasElement>(null);
  useLayoutEffect(() => {
    const element = canvas.current;
    if (!element || !picture) return;
    element.width = picture.width;
    element.height = picture.height;
    element.getContext("2d")?.drawImage(picture, 0, 0);
  }, [picture]);
  return (
    <span
      className="absolute inset-y-0 border-r border-black/25"
      style={{ left: x, width: tile.width }}
    >
      {picture ? (
        <canvas
          ref={canvas}
          className="size-full motion-safe:animate-in motion-safe:duration-300 motion-safe:fade-in-0"
        />
      ) : null}
    </span>
  );
}
