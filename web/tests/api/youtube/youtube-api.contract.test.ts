import { describe, expect, test } from "bun:test";
import { createYouTubeApi } from "@/api/youtube/create-youtube-api";
import type { VideoDetails } from "@/models/youtube/youtube-model";
import { scriptedChannels } from "../../fixtures/local-message-peer";

const link = {
  available: true,
  status: "linked",
  channel: { id: "UC1", title: "Orbit Diary", handle: "@orbitdiary", avatarUrl: null },
  errorCode: null,
  message: null,
};
const details: VideoDetails = {
  title: "[ADOFAI] Cry",
  description: "First line\n\n  spaces stay  ",
  tags: ["ADOFAI", "A Dance of Fire and Ice"],
  categoryId: "20",
  privacy: "unlisted",
  madeForKids: false,
};
const upload = {
  uploadId: "upload-1",
  runId: "run-1",
  levelName: "Cry",
  details,
  state: "uploading",
  uploadedBytes: 1_000,
  totalBytes: 4_000,
  bytesPerSecond: 500,
  video: null,
  errorCode: null,
  message: null,
  canResume: false,
};
const video = {
  videoId: "k7Vq2cRyG7w",
  url: "https://youtu.be/k7Vq2cRyG7w",
  title: details.title,
  privacy: "unlisted",
  channelTitle: null,
  uploadedAtUtc: "2026-12-23T00:00:00Z",
};

describe("YouTube IPC contract", () => {
  test("maps every action to one call and sends the details as they were written", async () => {
    const calls: unknown[] = [];
    const api = createYouTubeApi(
      scriptedChannels((method, params) => {
        calls.push([method, params]);
        if (method.endsWith("Upload")) return upload;
        if (method === "readRenderedVideo") return null;
        if (method === "revealRenderedVideo") return true;
        return link;
      }),
    );
    expect(await api.readRenderedVideo("run-1")).toBeNull();
    expect(await api.revealRenderedVideo("run-1")).toBe(true);
    await api.readLink();
    await api.startLink();
    await api.cancelLink();
    await api.unlink();
    await api.readUpload();
    await api.startUpload("run-1", "Cry", details);
    await api.resumeUpload("upload-1");
    await api.cancelUpload("upload-1");
    expect(calls).toEqual([
      ["readRenderedVideo", { runId: "run-1" }],
      ["revealRenderedVideo", { runId: "run-1" }],
      ["readYouTubeLink", {}],
      ["startYouTubeLink", {}],
      ["cancelYouTubeLink", {}],
      ["unlinkYouTube", {}],
      ["readYouTubeUpload", {}],
      ["startYouTubeUpload", { runId: "run-1", levelName: "Cry", details }],
      ["resumeYouTubeUpload", { uploadId: "upload-1" }],
      ["cancelYouTubeUpload", { uploadId: "upload-1" }],
    ]);
  });

  test("reports what the game refused with its code", async () => {
    const api = createYouTubeApi(
      scriptedChannels(() => ({
        error: { code: "youtube_quota_exceeded", message: "HTTP 403, quotaExceeded" },
      })),
    );
    await expect(api.startUpload("run-1", "Cry", details)).rejects.toMatchObject({
      kind: "domain",
      code: "youtube_quota_exceeded",
    });
  });

  test("knows when there is no upload", async () => {
    expect(await createYouTubeApi(scriptedChannels(() => null)).readUpload()).toBeNull();
  });

  test("only opens links that lead to YouTube", async () => {
    const withVideo = (url: string) =>
      createYouTubeApi(
        scriptedChannels(() => ({ ...upload, state: "completed", video: { ...video, url } })),
      ).readUpload();
    expect((await withVideo(video.url))?.video?.url).toBe(video.url);
    expect((await withVideo("https://www.youtube.com/watch?v=1"))?.state).toBe("completed");
    for (const url of ["http://youtu.be/1", "javascript:alert(1)", "https://youtu.be.example/1"])
      await expect(withVideo(url)).rejects.toMatchObject({ kind: "validation" });
  });

  test("rejects states it does not know", async () => {
    const api = createYouTubeApi(scriptedChannels(() => ({ ...link, status: "sort-of-linked" })));
    await expect(api.readLink()).rejects.toMatchObject({ kind: "validation" });
  });
});
