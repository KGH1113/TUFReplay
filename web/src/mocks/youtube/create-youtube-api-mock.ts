import type { YouTubeApi } from "@/api/youtube/youtube-api";
import type {
  VideoDetails,
  YouTubeLink,
  YouTubeUpload,
  YouTubeVideo,
} from "@/models/youtube/youtube-model";
import { uploadRunning } from "@/models/youtube/youtube-model";
import type { TransferredFile } from "@/ports/received-file";
import { ApiError } from "@/shared/errors/api-error";

const totalBytes = 412 * 1024 * 1024;
const channel = {
  id: "UC-mock",
  title: "Orbit Diary",
  handle: "@orbitdiary",
  avatarUrl:
    "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 88 88'%3E%3Crect width='88' height='88' fill='%23342140'/%3E%3Ccircle cx='31' cy='53' r='12' fill='%23ff8a3d'/%3E%3Ccircle cx='57' cy='35' r='12' fill='%233db4ff'/%3E%3C/svg%3E",
};

/**
 * `?mock=1&mockYouTube=…` starts in one situation. Without it the channel is linked, clears have
 * videos and uploads work.
 */
export type YouTubeScenario =
  | "unavailable"
  | "unlinked"
  | "expired"
  | "noname"
  | "nochannel"
  | "denied"
  | "quota"
  | "limit"
  | "rejected"
  | "failed"
  | "paused"
  | "offline"
  | "interrupted"
  | "private"
  /** The channel may not set thumbnails, until it is tried again. */
  | "unverified";

const uploadErrors: Partial<Record<YouTubeScenario, [code: string, message: string]>> = {
  quota: ["youtube_quota_exceeded", "HTTP 403, quotaExceeded: The daily limit was reached."],
  limit: ["youtube_upload_limit_reached", "HTTP 400, uploadLimitExceeded: Too many uploads."],
  rejected: ["youtube_title_invalid", "HTTP 400, invalidTitle: The video's title is invalid."],
  failed: ["youtube_upload_failed", "HTTP 400, badRequest: The request is invalid."],
};

function scenarioFromAddress(): YouTubeScenario | null {
  if (typeof window === "undefined") return null;
  return new URLSearchParams(window.location.search).get("mockYouTube") as YouTubeScenario | null;
}

export function createYouTubeApiMock({
  linkChanged = () => {},
  uploadChanged = () => {},
  uploaded = () => {},
  hasVideo = () => true,
  openVideo = async () => {
    throw new Error("The mock has no video.");
  },
  scenario = scenarioFromAddress(),
  stepMs = 250,
  signInMs = 3_000,
}: {
  linkChanged?: (link: YouTubeLink) => void;
  uploadChanged?: (upload: YouTubeUpload) => void;
  uploaded?: (runId: string, video: YouTubeVideo) => void;
  hasVideo?: (runId: string) => boolean;
  openVideo?: () => Promise<TransferredFile>;
  scenario?: YouTubeScenario | null;
  stepMs?: number;
  signInMs?: number;
} = {}): YouTubeApi {
  const link: YouTubeLink = {
    available: scenario !== "unavailable",
    status:
      scenario === "expired" || scenario === "noname"
        ? "expired"
        : scenario === "unlinked" ||
            scenario === "nochannel" ||
            scenario === "denied" ||
            scenario === "unavailable"
          ? "unlinked"
          : "linked",
    channel: null,
    errorCode: null,
    message: null,
  };
  if (link.status === "linked" || scenario === "expired") link.channel = channel;
  let upload: YouTubeUpload | null = null;
  let picture: Blob | null = null;
  let signIn: ReturnType<typeof setTimeout> | undefined;
  let progress: ReturnType<typeof setInterval> | undefined;
  let uploads = 0;

  const showLink = (change: Partial<YouTubeLink>) => {
    Object.assign(link, change);
    linkChanged(structuredClone(link));
    return structuredClone(link);
  };
  const showUpload = (change: Partial<YouTubeUpload>) => {
    if (!upload) throw new Error("Start a mock upload first.");
    upload = { ...upload, ...change };
    uploadChanged(structuredClone(upload));
    return structuredClone(upload);
  };

  /** YouTube's answer to the thumbnail, a moment after it was sent. */
  const answerThumbnail = () => {
    const refused = scenario === "unverified";
    scenario = refused ? null : scenario;
    return refused
      ? ({
          state: "failed",
          errorCode: "youtube_forbidden",
          message:
            "HTTP 403, forbidden: The authenticated user doesn't have permissions to upload and set custom video thumbnails.",
        } as const)
      : ({ state: "set", errorCode: null, message: null } as const);
  };

  const run = () => {
    clearInterval(progress);
    let waited = 0;
    let finishing = 0;
    progress = setInterval(() => {
      if (!upload || !uploadRunning(upload)) {
        clearInterval(progress);
        return;
      }
      if (upload.state === "finishing") {
        if (++finishing >= 6) showUpload({ state: "completed", thumbnail: answerThumbnail() });
        return;
      }
      const error = scenario ? uploadErrors[scenario] : undefined;
      if (error && upload.state === "preparing") {
        showUpload({
          state: "failed",
          errorCode: error[0],
          message: error[1],
          canResume: scenario !== "rejected",
        });
        return;
      }
      const half = upload.uploadedBytes >= totalBytes / 2;
      if (half && scenario === "interrupted") {
        scenario = null;
        showUpload({ state: "interrupted", bytesPerSecond: null, canResume: true });
        return;
      }
      if (half && (scenario === "paused" || scenario === "offline") && waited++ < 20) {
        const state = scenario === "paused" ? "paused" : "waiting";
        if (upload.state !== state) showUpload({ state, bytesPerSecond: null });
        return;
      }
      const uploadedBytes = Math.min(totalBytes, upload.uploadedBytes + totalBytes / 25);
      if (uploadedBytes < totalBytes) {
        showUpload({
          state: "uploading",
          uploadedBytes: Math.round(uploadedBytes),
          bytesPerSecond: (totalBytes / 25) * (1_000 / stepMs),
        });
        return;
      }
      const video: YouTubeVideo = {
        videoId: `k7Vq2cRyG7${uploads}`,
        url: `https://youtu.be/k7Vq2cRyG7${uploads}`,
        title: upload.details.title,
        privacy: scenario === "private" ? "private" : upload.details.privacy,
        channelTitle: link.channel?.title ?? null,
        uploadedAtUtc: new Date().toISOString(),
      };
      uploaded(upload.runId, video);
      const sent = { uploadedBytes: totalBytes, bytesPerSecond: null, video };
      if (upload.thumbnail)
        showUpload({
          ...sent,
          state: "finishing",
          thumbnail: { state: "sending", errorCode: null, message: null },
        });
      else showUpload({ ...sent, state: "completed" });
    }, stepMs);
  };

  const requireUpload = (uploadId: string) => {
    if (upload?.uploadId !== uploadId)
      throw new ApiError("This upload is no longer available.", {
        kind: "domain",
        code: "youtube_upload_not_found",
      });
    return upload;
  };

  return {
    async readRenderedVideo(runId) {
      if (!hasVideo(runId)) return null;
      return {
        runId,
        fileName: "TUFReplay-mock.mp4",
        directory: "/Users/example/Videos/TUFReplay",
        sizeBytes: totalBytes,
        width: 1920,
        height: 1080,
        frameRate: 60,
        renderedAtUtc: new Date().toISOString(),
      };
    },
    openRenderedVideo: () => openVideo(),
    async revealRenderedVideo() {
      return true;
    },
    async readLink() {
      return structuredClone(link);
    },
    async startLink() {
      clearTimeout(signIn);
      signIn = setTimeout(() => {
        const failed =
          scenario === "denied"
            ? "youtube_sign_in_cancelled"
            : scenario === "nochannel"
              ? "youtube_channel_missing"
              : null;
        // The next try works, so the way out of the problem can be seen too.
        scenario = null;
        if (failed) showLink({ status: "unlinked", errorCode: failed, message: failed });
        else showLink({ status: "linked", channel });
      }, signInMs);
      return showLink({ status: "linking", errorCode: null, message: null });
    },
    async cancelLink() {
      clearTimeout(signIn);
      return showLink({
        status:
          scenario === "expired" || scenario === "noname"
            ? "expired"
            : link.channel
              ? "linked"
              : "unlinked",
        errorCode: null,
        message: null,
      });
    },
    async unlink() {
      clearInterval(progress);
      upload = null;
      setTimeout(() => showLink({ status: "unlinked", channel: null }), stepMs * 4);
      return showLink({ status: "unlinking" });
    },
    async readUpload() {
      return upload && structuredClone(upload);
    },
    async startUpload(
      runId: string,
      levelName: string,
      details: VideoDetails,
      thumbnail: Blob | null,
    ) {
      if (uploadRunning(upload))
        throw new ApiError("Another video is still uploading.", {
          kind: "domain",
          code: "youtube_upload_busy",
        });
      picture = thumbnail;
      upload = {
        uploadId: `mock-upload-${++uploads}`,
        runId,
        levelName,
        details: structuredClone(details),
        thumbnail: thumbnail && { state: "waiting", errorCode: null, message: null },
        state: "preparing",
        uploadedBytes: 0,
        totalBytes,
        bytesPerSecond: null,
        video: null,
        errorCode: null,
        message: null,
        canResume: false,
      };
      run();
      return showUpload({});
    },
    async resumeUpload(uploadId) {
      requireUpload(uploadId);
      scenario = null;
      run();
      return showUpload({ state: "preparing", errorCode: null, message: null, canResume: false });
    },
    async cancelUpload(uploadId) {
      const current = requireUpload(uploadId);
      if (current.state === "completed") return structuredClone(current);
      clearInterval(progress);
      return showUpload({
        state: "cancelled",
        bytesPerSecond: null,
        errorCode: null,
        message: null,
        canResume: false,
      });
    },
    async readThumbnail(uploadId) {
      return upload?.uploadId === uploadId ? picture : null;
    },
    async retryThumbnail(uploadId) {
      requireUpload(uploadId);
      setTimeout(() => {
        if (upload?.uploadId === uploadId) showUpload({ thumbnail: answerThumbnail() });
      }, stepMs * 6);
      return showUpload({ thumbnail: { state: "sending", errorCode: null, message: null } });
    },
  };
}
