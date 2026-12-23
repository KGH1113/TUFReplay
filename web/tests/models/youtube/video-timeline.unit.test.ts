import { describe, expect, test } from "bun:test";
import {
  formatMoment,
  frameAt,
  maximumTimelineZoom,
  nearest,
  secondsOfFrame,
  sliderAtZoom,
  stepFrame,
  stripMoments,
  timelineTicks,
  zoomAtSlider,
} from "@/models/youtube/video-timeline";

describe("frames", () => {
  test("a frame's own time always leads back to it", () => {
    for (const frameRate of [30, 60, 120, 240])
      for (const frame of [0, 1, 2, 59, 1_000, 8_361])
        for (const seconds of [secondsOfFrame(frame, frameRate), frame / frameRate])
          expect(frameAt(seconds, frameRate)).toBe(frame);
  });

  test("steps one frame at a time and stops at both ends", () => {
    const step = (seconds: number, frames: number) => stepFrame(seconds, frames, 10, 60);
    expect(frameAt(step(1, 1), 60)).toBe(61);
    expect(frameAt(step(1, -1), 60)).toBe(59);
    expect(frameAt(step(0, -5), 60)).toBe(0);
    expect(frameAt(step(9.99, 5), 60)).toBe(599);
    expect(step(9.99, 5)).toBeLessThan(10);
  });
});

describe("the timeline", () => {
  test("goes from the whole video to a few seconds", () => {
    const maximum = maximumTimelineZoom(120);
    expect(maximum).toBe(60);
    expect(zoomAtSlider(0, maximum)).toBe(1);
    expect(zoomAtSlider(1, maximum)).toBeCloseTo(maximum);
    expect(sliderAtZoom(zoomAtSlider(0.3, maximum), maximum)).toBeCloseTo(0.3);
    // A clip shorter than the closest look has nothing to zoom into.
    expect(maximumTimelineZoom(1)).toBe(1);
    expect(sliderAtZoom(1, 1)).toBe(0);
  });

  test("writes round times that do not touch", () => {
    for (const [duration, zoom] of [
      [2, 1],
      [20, 1],
      [139.4, 1],
      [139.4, 12],
      [139.4, 60],
      [3_600, 1],
    ]) {
      const pixelsPerSecond = (900 * zoom) / duration;
      const { step, ticks } = timelineTicks({
        duration,
        pixelsPerSecond,
        from: 0,
        to: 900 / pixelsPerSecond,
      });
      expect(ticks[0]).toBe(0);
      expect(ticks.length).toBeGreaterThan(1);
      expect(step * pixelsPerSecond).toBeGreaterThanOrEqual(72);
      expect(ticks[ticks.length - 1]).toBeLessThanOrEqual(duration);
    }
    expect(timelineTicks({ duration: 60, pixelsPerSecond: 100, from: 10.5, to: 13 }).ticks).toEqual(
      [10, 11, 12, 13],
    );
  });

  test("fills the strip in view with pictures from their own places", () => {
    const strip = { duration: 100, contentWidth: 1_000, tileWidth: 100 };
    const all = stripMoments({ ...strip, from: 0, width: 1_000 });
    expect(all.map((tile) => tile.x)).toEqual([0, 100, 200, 300, 400, 500, 600, 700, 800, 900]);
    expect(all.map((tile) => Math.round(tile.seconds))).toEqual([
      5, 15, 25, 35, 45, 55, 65, 75, 85, 95,
    ]);
    expect(stripMoments({ ...strip, from: 250, width: 200 }).map((tile) => tile.x)).toEqual([
      200, 300, 400,
    ]);
    // The last picture can be cut off, but never lies beyond the video.
    const narrow = stripMoments({ ...strip, contentWidth: 930, from: 0, width: 930 });
    expect(narrow).toHaveLength(10);
    expect(narrow[9].seconds).toBeLessThan(100);
    expect(stripMoments({ ...strip, duration: 0, from: 0, width: 900 })).toEqual([]);
  });

  test("finds the nearest picture there is", () => {
    expect(nearest([], 1)).toBeNull();
    expect(nearest([1, 4, 9], 0)).toBe(1);
    expect(nearest([1, 4, 9], 6)).toBe(4);
    expect(nearest([1, 4, 9], 7)).toBe(9);
    expect(nearest([1, 4, 9], 90)).toBe(9);
  });
});

test("writes a moment like a player does", () => {
  expect(formatMoment(0)).toBe("0:00");
  expect(formatMoment(83.456)).toBe("1:23");
  expect(formatMoment(83.456, true)).toBe("1:23.45");
  expect(formatMoment(59.999, true)).toBe("0:59.99");
  expect(formatMoment(3_725)).toBe("62:05");
});
