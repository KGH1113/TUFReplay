import { describe, expect, test } from "bun:test";
import {
  centeredFraming,
  fitsThumbnail,
  maximumImageZoom,
  settleFraming,
  thumbnailAspect,
  thumbnailCrop,
  thumbnailMaximumBytes,
  thumbnailProblem,
  thumbnailSizes,
  zoomFraming,
} from "@/models/youtube/thumbnail";

const square = { width: 1000, height: 1000 };
const wide = { width: 4000, height: 1000 };
const video = { width: 1920, height: 1080 };

describe("framing a thumbnail", () => {
  test("shows as much of a picture as fits", () => {
    expect(thumbnailCrop(video, centeredFraming)).toEqual({ x: 0, y: 0, ...video });
    expect(thumbnailCrop(square, centeredFraming)).toEqual({
      x: 0,
      y: 218.75,
      width: 1000,
      height: 562.5,
    });
    const crop = thumbnailCrop(wide, centeredFraming);
    expect(crop.height).toBe(1000);
    expect(crop.width / crop.height).toBeCloseTo(thumbnailAspect);
  });

  test("never leaves a gap beside the picture", () => {
    for (const size of [square, wide, video])
      for (const zoom of [0.2, 1, 1.7, maximumImageZoom, 9])
        for (const x of [-1, 0, 0.4, 1, 3])
          for (const y of [-1, 0, 0.6, 1, 3]) {
            const crop = thumbnailCrop(size, settleFraming(size, { zoom, x, y }));
            expect(crop.x).toBeGreaterThanOrEqual(-0.001);
            expect(crop.y).toBeGreaterThanOrEqual(-0.001);
            expect(crop.x + crop.width).toBeLessThanOrEqual(size.width + 0.001);
            expect(crop.y + crop.height).toBeLessThanOrEqual(size.height + 0.001);
          }
  });

  test("zooms around the pointer", () => {
    const point = { x: 0.25, y: 0.75 };
    const start = settleFraming(video, { zoom: 2, x: 0.5, y: 0.5 });
    const under = (framing: typeof start) => {
      const crop = thumbnailCrop(video, framing);
      return [crop.x + point.x * crop.width, crop.y + point.y * crop.height];
    };
    const closer = zoomFraming(video, start, 3, point);
    expect(closer.zoom).toBe(3);
    expect(under(closer)[0]).toBeCloseTo(under(start)[0]);
    expect(under(closer)[1]).toBeCloseTo(under(start)[1]);
    expect(zoomFraming(video, closer, 0.5, point)).toEqual(centeredFraming);
  });

  test("uses a picture as it is only when nothing is lost", () => {
    expect(fitsThumbnail(video)).toBe(true);
    expect(fitsThumbnail({ width: 1366, height: 768 })).toBe(true);
    expect(fitsThumbnail(square)).toBe(false);
    expect(fitsThumbnail({ width: 1440, height: 900 })).toBe(false);
    // The right shape, but too small to look sharp.
    expect(fitsThumbnail({ width: 320, height: 180 })).toBe(false);
  });
});

describe("the picture that is sent", () => {
  test("has no more pixels than the source, and at least YouTube's usual size", () => {
    const widths = (crop: number) => thumbnailSizes(crop).map((size) => size.width);
    expect(widths(3840)).toEqual([3840, 2560, 1920, 1280]);
    expect(widths(1920)).toEqual([1920, 1280]);
    expect(widths(1280)).toEqual([1280]);
    expect(widths(300)).toEqual([1280]);
    expect(thumbnailSizes(1920)[0]).toEqual({ width: 1920, height: 1080 });
  });

  test("is never larger than what the game takes", async () => {
    const source = await Bun.file(
      new URL("../../../../src/TUFReplay/YouTube/Models/VideoThumbnail.cs", import.meta.url),
    ).text();
    const factors =
      source
        .match(/MaximumBytes = ([\d *]+);/)?.[1]
        .split("*")
        .map(Number) ?? [];
    expect(factors).toHaveLength(3);
    expect(thumbnailMaximumBytes).toBeLessThanOrEqual(factors.reduce((a, b) => a * b));
  });
});

test("names the problems a person can do something about", () => {
  expect(thumbnailProblem("youtube_forbidden")).toBe("verify");
  expect(thumbnailProblem("youtube_upload_limit_reached")).toBe("limit");
  expect(thumbnailProblem("youtube_connection_lost")).toBe("failed");
  expect(thumbnailProblem(null)).toBe("failed");
});
