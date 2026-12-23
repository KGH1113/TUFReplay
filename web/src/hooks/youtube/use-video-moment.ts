import { type RefObject, useEffect, useRef, useState } from "react";
import { useStableCallback } from "@/hooks/shared/use-stable-callback";
import { frameAt, secondsOfFrame, stepFrame } from "@/models/youtube/video-timeline";

/**
 * Finds one frame in a video. The time follows the pointer at once and the picture as fast as the
 * browser can look it up: only the last place asked for counts, so nothing queues up behind it.
 */
export function useVideoMoment({
  video,
  frameRate,
  start,
}: {
  video: RefObject<HTMLVideoElement | null>;
  frameRate: number;
  start: number;
}) {
  const [seconds, setSeconds] = useState(start);
  const [duration, setDuration] = useState(0);
  const [playing, setPlaying] = useState(false);
  const wanted = useRef<number | null>(null);
  const seeking = useRef(false);
  const waiting = useRef<(() => void)[]>([]);

  const lookUp = () => {
    const element = video.current;
    if (!element || seeking.current) return;
    const next = wanted.current;
    wanted.current = null;
    if (next !== null && Math.abs(element.currentTime - next) > 0.0005) {
      seeking.current = true;
      element.currentTime = next;
      return;
    }
    for (const done of waiting.current.splice(0)) done();
  };

  const seek = useStableCallback((next: number) => {
    video.current?.pause();
    const place = stepFrame(next, 0, duration || next + 1, frameRate);
    setSeconds(place);
    wanted.current = place;
    lookUp();
  });

  const step = useStableCallback((frames: number) => {
    const element = video.current;
    // The frame on screen is where it goes on from, also right after playing.
    const from = playing && element ? element.currentTime : seconds;
    seek(stepFrame(from, frames, duration, frameRate));
  });

  const toggle = useStableCallback(() => {
    const element = video.current;
    if (!element) return;
    if (element.paused) void element.play().catch(() => {});
    else element.pause();
  });

  /** Resolves when the picture on screen is the chosen one. */
  const settle = useStableCallback(async () => {
    const element = video.current;
    // While it plays, the time runs a little ahead of the picture.
    if (element && !element.paused) seek(element.currentTime);
    if (seeking.current || wanted.current !== null)
      await new Promise<void>((resolve) => waiting.current.push(resolve));
  });

  // The playhead follows the picture every frame while it plays, not four times a second.
  useEffect(() => {
    if (!playing) return;
    let frame = requestAnimationFrame(function follow() {
      if (video.current) setSeconds(video.current.currentTime);
      frame = requestAnimationFrame(follow);
    });
    return () => cancelAnimationFrame(frame);
  }, [playing, video]);

  const readDuration = (element: HTMLVideoElement) => {
    // Some files only know how long they are at their end.
    if (element.duration === Number.POSITIVE_INFINITY) {
      element.currentTime = Number.MAX_SAFE_INTEGER;
      return;
    }
    if (!Number.isFinite(element.duration)) return;
    if (duration === 0) wanted.current = stepFrame(start, 0, element.duration, frameRate);
    setDuration(element.duration);
    if (duration === 0) {
      setSeconds(wanted.current ?? 0);
      seeking.current = element.seeking;
      lookUp();
    }
  };

  return {
    seconds,
    duration,
    playing,
    seek,
    step,
    toggle,
    settle,
    /** What the video element has to tell. */
    events: {
      onDurationChange: (event: { currentTarget: HTMLVideoElement }) =>
        readDuration(event.currentTarget),
      onSeeked: () => {
        seeking.current = false;
        lookUp();
      },
      onPlay: () => setPlaying(true),
      onPause: (event: { currentTarget: HTMLVideoElement }) => {
        setPlaying(false);
        if (wanted.current === null && !seeking.current)
          setSeconds(
            secondsOfFrame(frameAt(event.currentTarget.currentTime, frameRate), frameRate),
          );
      },
    },
  };
}
