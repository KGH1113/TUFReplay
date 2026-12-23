/** The closest look at a video still shows this many seconds. */
const closestSeconds = 2;

/** How many frames a second a video has when nobody remembers, which is what most renders have. */
export const usualFrameRate = 60;

export function maximumTimelineZoom(duration: number) {
  return Math.max(1, duration / closestSeconds);
}

/** Each step along the slider zooms by the same factor. */
export function zoomAtSlider(position: number, maximum: number) {
  return maximum ** Math.min(1, Math.max(0, position));
}

export function sliderAtZoom(zoom: number, maximum: number) {
  return maximum <= 1 ? 0 : Math.log(zoom) / Math.log(maximum);
}

/** The frame on screen at a time. A frame starts a hair early, so rounding never misses it. */
export function frameAt(seconds: number, frameRate: number) {
  return Math.max(0, Math.floor(seconds * frameRate + 0.001));
}

/** The middle of a frame, so that seeking there never shows the one before it. */
export function secondsOfFrame(frame: number, frameRate: number) {
  return (frame + 0.5) / frameRate;
}

/** Another frame, a number of frames away, that stays inside the video. */
export function stepFrame(seconds: number, frames: number, duration: number, frameRate: number) {
  const last = Math.max(0, Math.ceil(duration * frameRate - 0.001) - 1);
  const frame = Math.min(last, Math.max(0, frameAt(seconds, frameRate) + frames));
  return secondsOfFrame(frame, frameRate);
}

const tickSteps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600];

/** The times written above the timeline: round ones, as many as fit without touching. */
export function timelineTicks({
  duration,
  pixelsPerSecond,
  from,
  to,
  gap = 72,
}: {
  duration: number;
  pixelsPerSecond: number;
  /** The seconds in view. */
  from: number;
  to: number;
  gap?: number;
}) {
  const step =
    tickSteps.find((seconds) => seconds * pixelsPerSecond >= gap) ??
    tickSteps[tickSteps.length - 1];
  const ticks: number[] = [];
  const last = Math.floor(Math.min(duration, to) / step + 0.001);
  for (let index = Math.max(0, Math.floor(from / step)); index <= last; index++)
    ticks.push(Math.round(index * step * 1_000) / 1_000);
  return { step, ticks };
}

/** Which moment every picture along the strip shows: the one in the middle of its place. */
export function stripMoments({
  duration,
  contentWidth,
  tileWidth,
  from,
  width,
}: {
  duration: number;
  contentWidth: number;
  tileWidth: number;
  /** The pixels in view. */
  from: number;
  width: number;
}) {
  if (duration <= 0 || contentWidth <= 0 || tileWidth <= 0) return [];
  const moments: { x: number; seconds: number }[] = [];
  const last = Math.min(contentWidth, from + width);
  for (let index = Math.max(0, Math.floor(from / tileWidth)); index * tileWidth < last; index++) {
    const x = index * tileWidth;
    const middle = Math.min(x + tileWidth / 2, contentWidth - 1);
    moments.push({ x, seconds: (middle / contentWidth) * duration });
  }
  return moments;
}

/** The value nearest to another in a sorted list, or null in an empty one. */
export function nearest(sorted: readonly number[], value: number) {
  let low = 0;
  let high = sorted.length;
  while (low < high) {
    const middle = (low + high) >> 1;
    if (sorted[middle] < value) low = middle + 1;
    else high = middle;
  }
  const after = sorted[low];
  const before = sorted[low - 1];
  if (after === undefined) return before ?? null;
  return before !== undefined && value - before <= after - value ? before : after;
}

/** "1:23", or with hundredths "1:23.45". */
export function formatMoment(seconds: number, hundredths = false) {
  // Rounded down, so that a time never says more than the video has.
  const total = Math.floor(Math.max(0, seconds) * 100 + 0.001);
  const minutes = Math.floor(total / 6_000);
  const rest = String(Math.floor((total % 6_000) / 100)).padStart(2, "0");
  const fraction = hundredths ? `.${String(total % 100).padStart(2, "0")}` : "";
  return `${minutes}:${rest}${fraction}`;
}
