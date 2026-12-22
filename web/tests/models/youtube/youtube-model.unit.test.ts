import { describe, expect, test } from "bun:test";
import { nextQuotaReset } from "@/models/youtube/quota-reset";
import {
  descriptionBytes,
  parseTags,
  tagsLength,
  videoDetailsProblems,
} from "@/models/youtube/video-details";
import { uploadPercent, uploadRunning, uploadSecondsLeft } from "@/models/youtube/youtube-model";

const good = { title: "Cry", description: "", tags: [] as string[] };

describe("video details", () => {
  // The same limits as VideoDetailsRules in the mod.
  test("finds what YouTube would refuse before it is sent", () => {
    expect(videoDetailsProblems(good)).toEqual({});
    expect(videoDetailsProblems({ ...good, title: "a".repeat(100) })).toEqual({});
    expect(videoDetailsProblems({ ...good, title: "a".repeat(101) })).toEqual({ title: "tooLong" });
    expect(videoDetailsProblems({ ...good, title: "  " })).toEqual({ title: "empty" });
    expect(videoDetailsProblems({ ...good, title: "I <3 this" })).toEqual({
      title: "angleBracket",
    });
    expect(videoDetailsProblems({ ...good, description: "가".repeat(1_666) })).toEqual({});
    expect(videoDetailsProblems({ ...good, description: "가".repeat(1_667) })).toEqual({
      description: "tooLong",
    });
    expect(videoDetailsProblems({ ...good, tags: ["a".repeat(501)] })).toEqual({ tags: "tooLong" });
    expect(videoDetailsProblems({ ...good, tags: ["<b>"] })).toEqual({ tags: "angleBracket" });
  });

  test("counts like YouTube does", () => {
    expect(descriptionBytes("a가🎵")).toBe(8);
    expect(tagsLength([])).toBe(0);
    expect(tagsLength(["a", "b c"])).toBe(7);
  });

  test("splits typed tags without empty ones and repeats", () => {
    expect(parseTags(" ADOFAI, 얼불춤,,\nADOFAI , fire and ice ")).toEqual([
      "ADOFAI",
      "얼불춤",
      "fire and ice",
    ]);
  });
});

describe("upload progress", () => {
  const upload = { uploadedBytes: 999, totalBytes: 1_000, bytesPerSecond: 10 };

  test("says 100 only when everything has left", () => {
    expect(uploadPercent({ ...upload, state: "uploading" })).toBe(99);
    expect(uploadPercent({ ...upload, state: "completed" })).toBe(100);
    expect(uploadPercent({ uploadedBytes: 0, totalBytes: 0, state: "preparing" })).toBe(0);
  });

  test("tells the remaining time only when it can", () => {
    expect(uploadSecondsLeft({ ...upload, uploadedBytes: 0 })).toBe(100);
    expect(uploadSecondsLeft({ ...upload, bytesPerSecond: null })).toBeNull();
    expect(uploadSecondsLeft({ ...upload, bytesPerSecond: 0 })).toBeNull();
  });

  test("counts standing back and waiting as running", () => {
    for (const state of ["preparing", "uploading", "paused", "waiting"] as const)
      expect(uploadRunning({ state })).toBe(true);
    for (const state of ["interrupted", "completed", "failed", "cancelled"] as const)
      expect(uploadRunning({ state })).toBe(false);
    expect(uploadRunning(null)).toBe(false);
  });
});

describe("daily allowance", () => {
  test.each([
    ["winter", "2026-12-23T04:30:15.400Z", "2026-12-23T08:00:00.000Z"],
    ["summer", "2026-07-01T12:00:00.000Z", "2026-07-02T07:00:00.000Z"],
    ["exactly midnight", "2026-12-23T08:00:00.000Z", "2026-12-24T08:00:00.000Z"],
    ["the day clocks go forward", "2027-03-14T09:00:00.000Z", "2027-03-15T07:00:00.000Z"],
    ["the day clocks go back", "2026-11-01T08:00:00.000Z", "2026-11-02T08:00:00.000Z"],
  ])("starts again at the next midnight in Pacific time: %s", (_name, now, reset) => {
    expect(nextQuotaReset(new Date(now)).toISOString()).toBe(reset);
  });
});
