import type { SetupStepState, SetupSteps } from "@/models/downloads/orbit-render-setup";
import type { VideoDetailsField } from "@/models/youtube/video-details";
import {
  uploadRunning,
  type YouTubeLink,
  type YouTubeUpload,
  type YouTubeVideo,
} from "@/models/youtube/youtube-model";

/** What the upload window shows. Only `ready`, `busy`, `cancelled` and `problem` let details change. */
export type UploadView =
  /** The channel or the video is still missing. */
  | { kind: "steps" }
  | { kind: "ready" }
  /** Another run's video is uploading, and only one can. */
  | { kind: "busy"; upload: YouTubeUpload }
  /** Null until the game has answered the start. */
  | { kind: "progress"; upload: YouTubeUpload | null }
  | { kind: "stopped"; upload: YouTubeUpload; reason: StopReason }
  | { kind: "done"; video: YouTubeVideo; privacyChanged: boolean }
  | { kind: "cancelled" }
  | { kind: "problem"; code: string };

export type StopReason = "gameClosed" | "connectionLost" | "relinked";

export function describeUpload({
  runId,
  shownUploadId,
  upload,
  linked,
  hasVideo,
  online,
  starting,
  startError,
}: {
  runId: string;
  /** The upload this window started or was opened for. An older one of the same run stays away. */
  shownUploadId: string | null;
  upload: YouTubeUpload | null;
  linked: boolean;
  hasVideo: boolean;
  online: boolean;
  starting: boolean;
  startError: string | null;
}): UploadView {
  const own = upload?.runId === runId && upload.uploadId === shownUploadId ? upload : null;
  if (starting) return { kind: "progress", upload: null };
  if (own?.state === "completed" && own.video)
    return {
      kind: "done",
      video: own.video,
      privacyChanged: own.video.privacy !== own.details.privacy,
    };
  if (own && uploadRunning(own))
    // Without the game nothing moves; it brings the upload back as interrupted when it returns.
    return online
      ? { kind: "progress", upload: own }
      : { kind: "stopped", upload: own, reason: "gameClosed" };
  if (!linked || !hasVideo) return { kind: "steps" };
  if (upload && upload.runId !== runId && uploadRunning(upload)) return { kind: "busy", upload };
  if (startError) return { kind: "problem", code: startError };
  if (own?.state === "interrupted")
    return {
      kind: "stopped",
      upload: own,
      reason: own.errorCode === "youtube_connection_lost" ? "connectionLost" : "gameClosed",
    };
  if (
    own?.state === "failed" &&
    own.canResume &&
    (own.errorCode === "youtube_link_expired" || own.errorCode === "youtube_permission_missing")
  )
    return { kind: "stopped", upload: own, reason: "relinked" };
  if (own?.state === "failed")
    return { kind: "problem", code: own.errorCode ?? "youtube_upload_failed" };
  return own?.state === "cancelled" ? { kind: "cancelled" } : { kind: "ready" };
}

/** True once the details were sent, when they are shown as they went out. */
export function detailsLocked(view: UploadView) {
  return view.kind === "progress" || view.kind === "stopped" || view.kind === "done";
}

/** The run's video: never made, made but gone from its folder, or there. */
export type VideoState = "none" | "missing" | "ready";

/** Link the channel, make the video, check and upload: one state for each step. */
export function uploadSteps(
  link: Pick<YouTubeLink, "status" | "errorCode"> | null,
  video: VideoState,
): SetupSteps {
  const linked = link?.status === "linked";
  const linkStep: SetupStepState = linked
    ? "done"
    : link?.status === "linking" || link?.status === "unlinking"
      ? "working"
      : link?.status === "expired" || link?.errorCode
        ? "attention"
        : "current";
  const videoStep: SetupStepState =
    video === "ready"
      ? "done"
      : video === "missing"
        ? "attention"
        : linked
          ? "current"
          : "upcoming";
  return [linkStep, videoStep, "upcoming"];
}

/** The text for a problem, the field it is about, and the button that gets on from there. */
export interface UploadProblem {
  text:
    | "quota"
    | "limit"
    | "title"
    | "description"
    | "tags"
    | "details"
    | "thumbnail"
    | "video"
    | "videoChanged"
    | "channel"
    | "service"
    | "offline"
    | "credentials"
    | "permission"
    | "channelMissing"
    | "game"
    | "failed";
  field?: VideoDetailsField;
  /** `edit` waits until the details changed, because sending the same again cannot work. */
  action: "retry" | "edit" | "byHand" | "link" | "createChannel";
}

const problems: Record<string, UploadProblem> = {
  youtube_quota_exceeded: { text: "quota", action: "byHand" },
  youtube_upload_limit_reached: { text: "limit", action: "retry" },
  youtube_title_invalid: { text: "title", field: "title", action: "edit" },
  youtube_description_invalid: { text: "description", field: "description", action: "edit" },
  youtube_tags_invalid: { text: "tags", field: "tags", action: "edit" },
  youtube_details_rejected: { text: "details", action: "edit" },
  youtube_thumbnail_invalid: { text: "thumbnail", action: "edit" },
  youtube_upload_rejected: { text: "video", action: "retry" },
  youtube_video_changed: { text: "videoChanged", action: "retry" },
  youtube_forbidden: { text: "channel", action: "retry" },
  youtube_api_disabled: { text: "service", action: "byHand" },
  youtube_unavailable: { text: "service", action: "byHand" },
  youtube_offline: { text: "offline", action: "retry" },
  youtube_connection_lost: { text: "offline", action: "retry" },
  youtube_credentials_unavailable: { text: "credentials", action: "retry" },
  youtube_permission_missing: { text: "permission", action: "link" },
  youtube_channel_missing: { text: "channelMissing", action: "createChannel" },
  ipc_unavailable: { text: "game", action: "retry" },
};

export function uploadProblem(code: string): UploadProblem {
  return problems[code] ?? { text: "failed", action: "retry" };
}

const linkProblems = {
  youtube_sign_in_cancelled: "cancelled",
  youtube_sign_in_timeout: "timeout",
  youtube_permission_missing: "permission",
  youtube_channel_missing: "channelMissing",
  youtube_offline: "offline",
  youtube_credentials_unavailable: "credentials",
  youtube_upload_busy: "busy",
} as const;

export type LinkProblem = (typeof linkProblems)[keyof typeof linkProblems] | "failed";

/** Which text explains why linking did not work. */
export function linkProblem(code: string): LinkProblem {
  return linkProblems[code as keyof typeof linkProblems] ?? "failed";
}

/** True when the plain text cannot name the cause, so the technical message is offered as well. */
export function linkProblemNeedsDetails(code: string) {
  return ["failed", "offline", "credentials"].includes(linkProblem(code));
}

/** What a run's menu and row say about its video on YouTube. */
export type RunUpload = "none" | "running" | "stopped" | "failed" | "uploaded";

export function describeRunUpload(
  upload: Pick<YouTubeUpload, "state"> | null,
  video: YouTubeVideo | null,
): RunUpload {
  if (uploadRunning(upload)) return "running";
  if (upload?.state === "interrupted") return "stopped";
  if (video) return "uploaded";
  return upload?.state === "failed" ? "failed" : "none";
}
