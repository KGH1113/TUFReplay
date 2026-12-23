import { describe, expect, test } from "bun:test";
import {
  createYouTubeApiMock,
  type YouTubeScenario,
} from "@/mocks/youtube/create-youtube-api-mock";
import type { YouTubeLink, YouTubeUpload } from "@/models/youtube/youtube-model";
import { youTubeLinkSchema, youTubeUploadSchema } from "@/schemas/youtube/youtube-schema";

const details = {
  title: "Cry",
  description: "",
  tags: [],
  categoryId: "20",
  privacy: "unlisted" as const,
  madeForKids: false,
};

function mock(scenario: YouTubeScenario | null) {
  const links: YouTubeLink[] = [];
  const uploads: YouTubeUpload[] = [];
  const uploaded: string[] = [];
  const api = createYouTubeApiMock({
    scenario,
    stepMs: 1,
    signInMs: 1,
    linkChanged: (link) => links.push(youTubeLinkSchema.parse(link)),
    uploadChanged: (upload) => uploads.push(youTubeUploadSchema.parse(upload)),
    uploaded: (runId) => uploaded.push(runId),
  });
  const until = async (done: () => boolean) => {
    for (let tries = 0; tries < 1_000 && !done(); tries++) await Bun.sleep(1);
    expect(done()).toBe(true);
  };
  return { api, links, uploads, uploaded, until };
}

describe("YouTube mock", () => {
  test("links a channel and uploads to it like the game does", async () => {
    const { api, links, uploads, uploaded, until } = mock("unlinked");
    expect((await api.startLink()).status).toBe("linking");
    await until(() => links.at(-1)?.status === "linked");
    await api.startUpload("run-1", "Cry", details, null);
    await expect(api.startUpload("run-2", "Cry", details, null)).rejects.toMatchObject({
      code: "youtube_upload_busy",
    });
    await until(() => uploads.at(-1)?.state === "completed");
    expect(uploads.at(-1)?.video?.privacy).toBe("unlisted");
    expect(uploaded).toEqual(["run-1"]);
  });

  test("can show every way an upload ends", async () => {
    for (const [scenario, state, code] of [
      ["quota", "failed", "youtube_quota_exceeded"],
      ["limit", "failed", "youtube_upload_limit_reached"],
      ["rejected", "failed", "youtube_title_invalid"],
      ["failed", "failed", "youtube_upload_failed"],
      ["interrupted", "interrupted", null],
    ] as const) {
      const { api, uploads, until } = mock(scenario);
      await api.startUpload("run-1", "Cry", details, null);
      await until(() => uploads.at(-1)?.state === state);
      expect(uploads.at(-1)?.errorCode).toBe(code);
      if (!uploads.at(-1)?.canResume) continue;
      await api.resumeUpload(uploads.at(-1)?.uploadId ?? "");
      await until(() => uploads.at(-1)?.state === "completed");
    }
    const { api, uploads, until } = mock("private");
    await api.startUpload("run-1", "Cry", details, null);
    await until(() => uploads.at(-1)?.state === "completed");
    expect(uploads.at(-1)?.video?.privacy).toBe("private");
  });

  test("adds a thumbnail after the video, or on the second try", async () => {
    const picture = new Blob(["picture"]);
    for (const scenario of [null, "unverified"] as const) {
      const { api, uploads, until } = mock(scenario);
      const { uploadId } = await api.startUpload("run-1", "Cry", details, picture);
      expect(await api.readThumbnail(uploadId)).toBe(picture);
      await until(() => uploads.at(-1)?.state === "completed");
      const finishing = uploads.find((upload) => upload.state === "finishing");
      expect(finishing?.video).not.toBeNull();
      expect(finishing?.thumbnail?.state).toBe("sending");
      if (scenario === null) {
        expect(uploads.at(-1)?.thumbnail?.state).toBe("set");
        continue;
      }
      expect(uploads.at(-1)?.thumbnail?.errorCode).toBe("youtube_forbidden");
      expect((await api.retryThumbnail(uploadId)).state).toBe("completed");
      await until(() => uploads.at(-1)?.thumbnail?.state === "set");
    }
  });

  test("continues by itself after a run or a lost connection", async () => {
    for (const [scenario, state] of [
      ["paused", "paused"],
      ["offline", "waiting"],
    ] as const) {
      const { api, uploads, until } = mock(scenario);
      await api.startUpload("run-1", "Cry", details, null);
      await until(() => uploads.at(-1)?.state === "completed");
      expect(uploads.map((upload) => upload.state)).toContain(state);
    }
  });
});
