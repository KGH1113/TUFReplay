import {
  type PointerEvent,
  useCallback,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
} from "react";
import { useElementWidth } from "@/hooks/shared/use-element-width";
import { useStableCallback } from "@/hooks/shared/use-stable-callback";
import { maximumTimelineZoom } from "@/models/youtube/video-timeline";

/** How close to an edge the pointer pulls the timeline along. */
const edge = 28;

/**
 * Where a timeline is looked at: how it scrolls, zooms and follows its playhead, and which moment
 * the pointer drags the playhead to.
 */
export function useTimelineView({
  duration,
  seconds,
  playing,
  zoom,
  inset,
  onZoom,
  onSeek,
}: {
  duration: number;
  seconds: number;
  playing: boolean;
  /** 1 shows the whole video. */
  zoom: number;
  /** The room beside the video at both ends, in pixels. */
  inset: number;
  onZoom: (zoom: number) => void;
  onSeek: (seconds: number) => void;
}) {
  const { ref: measure, width } = useElementWidth<HTMLDivElement>();
  const scroller = useRef<HTMLDivElement | null>(null);
  const [from, setFrom] = useState(0);
  const [scrubbing, setScrubbing] = useState(false);
  const pointerX = useRef(0);
  /** The whole video in pixels. */
  const track = Math.max(0, width - inset * 2) * zoom;
  const xOf = (moment: number) => inset + (duration > 0 ? (moment / duration) * track : 0);
  const playhead = xOf(seconds);

  // The wheel turns faster than the page draws, so it adds up here.
  const wantedZoom = useRef(zoom);
  /** What pinching keeps in place: the moment under the pointer. */
  const pinched = useRef<{ moment: number; x: number } | null>(null);
  const shownZoom = useRef(zoom);
  // biome-ignore lint/correctness/useExhaustiveDependencies: Only another zoom moves the view.
  useLayoutEffect(() => {
    const element = scroller.current;
    if (!element || shownZoom.current === zoom) return;
    // Everything else zooms around the playhead, or the middle when it is out of view.
    const before = inset + (seconds / duration) * ((track / zoom) * shownZoom.current);
    const visible = before >= element.scrollLeft && before <= element.scrollLeft + width;
    const kept = pinched.current ?? {
      moment: seconds,
      x: visible ? before - element.scrollLeft : width / 2,
    };
    pinched.current = null;
    shownZoom.current = wantedZoom.current = zoom;
    element.scrollLeft = xOf(kept.moment) - kept.x;
    setFrom(element.scrollLeft);
  }, [zoom]);

  // The playhead stays in view as it moves, and the strip runs under it while the video plays.
  const shownSeconds = useRef(seconds);
  useLayoutEffect(() => {
    const element = scroller.current;
    const moved = shownSeconds.current !== seconds;
    shownSeconds.current = seconds;
    if (!element || !moved || scrubbing || track <= width) return;
    if (playing) {
      element.scrollLeft += (playhead - width / 2 - element.scrollLeft) * 0.18;
      return;
    }
    const margin = inset * 2;
    if (playhead < element.scrollLeft + margin) element.scrollLeft = playhead - margin;
    else if (playhead > element.scrollLeft + width - margin)
      element.scrollLeft = playhead - width + margin;
  }, [seconds, playhead, playing, scrubbing, track, width, inset]);

  const scrub = useStableCallback(() => {
    const element = scroller.current;
    if (!element || track <= 0) return;
    const x = pointerX.current - element.getBoundingClientRect().left + element.scrollLeft - inset;
    onSeek((Math.min(track, Math.max(0, x)) / track) * duration);
  });

  // Held near an edge, a dragged playhead pulls the timeline along.
  useEffect(() => {
    if (!scrubbing) return;
    let frame = requestAnimationFrame(function pull() {
      const element = scroller.current;
      if (element) {
        const { left, right } = element.getBoundingClientRect();
        const past =
          Math.min(0, pointerX.current - left - edge) +
          Math.max(0, pointerX.current - right + edge);
        const before = element.scrollLeft;
        element.scrollLeft += Math.sign(past) * Math.min(24, Math.abs(past) * 0.35);
        if (element.scrollLeft !== before) scrub();
      }
      frame = requestAnimationFrame(pull);
    });
    return () => cancelAnimationFrame(frame);
  }, [scrubbing, scrub]);

  const onWheel = useStableCallback((event: WheelEvent) => {
    const element = scroller.current;
    if (!element || duration <= 0) return;
    const lines = event.deltaMode === 1;
    if (event.ctrlKey || event.metaKey) {
      event.preventDefault();
      const x = event.clientX - element.getBoundingClientRect().left;
      pinched.current = { moment: ((element.scrollLeft + x - inset) / track) * duration, x };
      const next = wantedZoom.current * Math.exp(-event.deltaY * (lines ? 0.12 : 0.01));
      wantedZoom.current = Math.min(maximumTimelineZoom(duration), Math.max(1, next));
      onZoom(wantedZoom.current);
    } else if (zoom > 1 && Math.abs(event.deltaY) > Math.abs(event.deltaX)) {
      event.preventDefault();
      element.scrollLeft += event.deltaY * (lines ? 24 : 1);
    }
  });

  return {
    ref: useCallback(
      (element: HTMLDivElement | null) => {
        measure(element);
        // React listens for the wheel passively, which could not keep the page from zooming.
        scroller.current?.removeEventListener("wheel", onWheel);
        element?.addEventListener("wheel", onWheel, { passive: false });
        scroller.current = element;
      },
      [measure, onWheel],
    ),
    width,
    track,
    /** The first pixel in view. */
    from,
    xOf,
    scrubbing,
    events: {
      onScroll: () => setFrom(scroller.current?.scrollLeft ?? 0),
      onPointerDown: (event: PointerEvent<HTMLDivElement>) => {
        const element = event.currentTarget;
        const bottom = element.getBoundingClientRect().top + element.clientHeight;
        // The scrollbar under the strip belongs to the browser.
        if (event.button !== 0 || event.clientY > bottom) return;
        event.preventDefault();
        element.focus({ preventScroll: true });
        element.setPointerCapture(event.pointerId);
        pointerX.current = event.clientX;
        setScrubbing(true);
        scrub();
      },
      onPointerMove: (event: PointerEvent) => {
        pointerX.current = event.clientX;
        if (scrubbing) scrub();
      },
      onPointerUp: () => setScrubbing(false),
      onPointerCancel: () => setScrubbing(false),
    },
  };
}
