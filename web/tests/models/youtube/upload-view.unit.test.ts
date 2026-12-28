import { beforeAll, describe, expect, test } from "bun:test";
import i18n, { initializeI18n } from "@/i18n/i18n";
import { formatQuotaReset, formatTimeLeft } from "@/models/youtube/upload-text";
import {
  describeRunUpload,
  describeUpload,
  detailsLocked,
  linkProblem,
  uploadProblem,
  uploadSteps,
} from "@/models/youtube/upload-view";
import {
  uploadPercent,
  type YouTubeUpload,
  type YouTubeVideo,
} from "@/models/youtube/youtube-model";

beforeAll(initializeI18n);

const video: YouTubeVideo = {
  videoId: "k7Vq2cRyG7w",
  url: "https://youtu.be/k7Vq2cRyG7w",
  title: "Cry",
  privacy: "unlisted",
  channelTitle: "Orbit Diary",
  uploadedAtUtc: "2026-12-23T00:00:00Z",
};
const upload: YouTubeUpload = {
  uploadId: "upload-1",
  runId: "run-1",
  levelName: "Cry",
  details: {
    title: "Cry",
    description: "",
    tags: [],
    categoryId: "20",
    privacy: "unlisted",
    madeForKids: false,
  },
  thumbnail: null,
  state: "uploading",
  uploadedBytes: 40,
  totalBytes: 100,
  bytesPerSecond: 1,
  video: null,
  errorCode: null,
  message: null,
  canResume: false,
};
const window = {
  runId: "run-1",
  shownUploadId: "upload-1" as string | null,
  upload: null as YouTubeUpload | null,
  linked: true,
  hasVideo: true,
  online: true,
  starting: false,
  startError: null as string | null,
};
const kind = (change: Partial<typeof window>) => describeUpload({ ...window, ...change }).kind;

describe("the upload window", () => {
  test("shows the steps while the channel or the video is missing", () => {
    expect(kind({ linked: false })).toBe("steps");
    expect(kind({ hasVideo: false })).toBe("steps");
    expect(kind({})).toBe("ready");
  });

  test("follows its own upload, whatever became of the link or the file", () => {
    expect(kind({ upload, linked: false, hasVideo: false })).toBe("progress");
    expect(kind({ starting: true })).toBe("progress");
    const finished = { ...upload, state: "completed" as const, video };
    expect(describeUpload({ ...window, upload: finished, linked: false })).toEqual({
      kind: "done",
      video,
      privacyChanged: false,
    });
    const hidden = { ...finished, video: { ...video, privacy: "private" as const } };
    expect(describeUpload({ ...window, upload: hidden })).toMatchObject({ privacyChanged: true });
  });

  test("stays with the upload until its thumbnail has followed the video", () => {
    const finishing = { ...upload, state: "finishing" as const, video };
    expect(kind({ upload: finishing })).toBe("progress");
    expect(detailsLocked(describeUpload({ ...window, upload: finishing }))).toBe(true);
    expect(uploadPercent(finishing)).toBe(100);
    expect(describeRunUpload(finishing, video)).toBe("running");
    // Without its thumbnail the video is on YouTube all the same.
    const thumbnail = { state: "failed" as const, errorCode: "youtube_forbidden", message: null };
    expect(kind({ upload: { ...finishing, state: "completed", thumbnail } })).toBe("done");
  });

  test("leaves an older upload of the same run alone", () => {
    const finished = { ...upload, state: "completed" as const, video };
    expect(kind({ upload: finished, shownUploadId: null })).toBe("ready");
  });

  test("waits for another run's upload", () => {
    const other = { ...upload, runId: "run-2" };
    expect(kind({ upload: other })).toBe("busy");
    expect(kind({ upload: { ...other, state: "completed" } })).toBe("ready");
  });

  test("says why an upload stopped", () => {
    const reason = (change: Partial<YouTubeUpload>, online = true) =>
      describeUpload({ ...window, online, upload: { ...upload, ...change } });
    expect(reason({}, false)).toMatchObject({ kind: "stopped", reason: "gameClosed" });
    expect(reason({ state: "interrupted" })).toMatchObject({ reason: "gameClosed" });
    expect(reason({ state: "interrupted", errorCode: "youtube_connection_lost" })).toMatchObject({
      reason: "connectionLost",
    });
    for (const errorCode of ["youtube_link_expired", "youtube_permission_missing"]) {
      const expired = { state: "failed" as const, errorCode, canResume: true };
      expect(reason(expired)).toMatchObject({ kind: "stopped", reason: "relinked" });
      expect(kind({ upload: { ...upload, ...expired }, linked: false })).toBe("steps");
    }
  });

  test("shows failures with the details open for changes", () => {
    const failed = { ...upload, state: "failed" as const, errorCode: "youtube_title_invalid" };
    const view = describeUpload({ ...window, upload: failed });
    expect(view).toEqual({ kind: "problem", code: "youtube_title_invalid" });
    expect(detailsLocked(view)).toBe(false);
    expect(kind({ startError: "youtube_offline" })).toBe("problem");
    expect(kind({ upload: { ...upload, state: "cancelled" } })).toBe("cancelled");
    expect(detailsLocked(describeUpload({ ...window, upload }))).toBe(true);
  });
});

test("the steps point at what is missing", () => {
  const link = (status: "unlinked" | "linking" | "linked" | "expired", errorCode?: string) => ({
    status,
    errorCode: errorCode ?? null,
  });
  expect(uploadSteps(link("unlinked"), "none")).toEqual(["current", "upcoming", "upcoming"]);
  expect(uploadSteps(link("linking"), "ready")).toEqual(["working", "done", "upcoming"]);
  expect(uploadSteps(link("linked"), "none")).toEqual(["done", "current", "upcoming"]);
  expect(uploadSteps(link("linked"), "missing")).toEqual(["done", "attention", "upcoming"]);
  expect(uploadSteps(link("expired"), "ready")).toEqual(["attention", "done", "upcoming"]);
  expect(uploadSteps(link("unlinked", "youtube_offline"), "ready")[0]).toBe("attention");
});

test("a run's menu follows its upload before its older video", () => {
  expect(describeRunUpload(null, null)).toBe("none");
  expect(describeRunUpload(null, video)).toBe("uploaded");
  expect(describeRunUpload({ state: "paused" }, video)).toBe("running");
  expect(describeRunUpload({ state: "interrupted" }, video)).toBe("stopped");
  expect(describeRunUpload({ state: "failed" }, null)).toBe("failed");
  expect(describeRunUpload({ state: "cancelled" }, null)).toBe("none");
});

describe("errors from the game", () => {
  test("every code has its own words and a way on", async () => {
    const source = await Bun.file(
      new URL("../../../../src/TUFReplay/YouTube/YouTubeErrors.cs", import.meta.url),
    ).text();
    const codes = [...source.matchAll(/"(youtube_[a-z_]+)"/g)].map(([, code]) => code);
    expect(codes.length).toBeGreaterThan(20);
    // The steps, the wait for another upload and a second try say these.
    const elsewhere = [
      "youtube_not_linked",
      "youtube_link_expired",
      "youtube_video_missing",
      "youtube_upload_busy",
      "youtube_upload_not_found",
      "youtube_upload_failed",
      "youtube_sign_in_failed",
    ];
    const unknown = codes.filter(
      (code) =>
        !elsewhere.includes(code) &&
        uploadProblem(code).text === "failed" &&
        linkProblem(code) === "failed",
    );
    expect(unknown).toEqual([]);
  });

  test("the text exists in both languages", () => {
    for (const language of ["en", "ko"]) {
      const t = i18n.getFixedT(language, "youtube");
      expect(t("problems.quota.about", { time: "5 PM" })).toContain("5 PM");
    }
  });
});

describe("times", () => {
  const en = () => i18n.getFixedT("en", "youtube");

  test("round to minutes and never count down seconds", () => {
    expect(formatTimeLeft(null, en())).toBeNull();
    expect(formatTimeLeft(12, en())).toBe("Almost done");
    expect(formatTimeLeft(82, en())).toBe("About 1 min left");
    expect(formatTimeLeft(82, en(), "leftShort")).toBe("1 min left");
    expect(formatTimeLeft(4_800, en())).toBe("About 1 h 20 min left");
    expect(formatTimeLeft(150, i18n.getFixedT("ko", "youtube"))).toBe("약 3분 남음");
  });

  test("tell when uploads open again in local time", () => {
    const seoul = "Asia/Seoul";
    // Midnight in Los Angeles is 5 PM in Seoul in winter.
    expect(formatQuotaReset(en(), "en", new Date("2026-12-23T03:00:00Z"), seoul)).toBe(
      "today at 5:00 PM",
    );
    expect(formatQuotaReset(en(), "en", new Date("2026-12-23T10:00:00Z"), seoul)).toBe(
      "tomorrow at 5:00 PM",
    );
  });
});
