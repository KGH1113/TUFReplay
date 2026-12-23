import type { z } from "zod";
import type {
  renderedVideoSchema,
  videoDetailsSchema,
  videoPrivacySchema,
  youTubeChannelSchema,
  youTubeLinkSchema,
  youTubeThumbnailSchema,
  youTubeUploadSchema,
  youTubeVideoSchema,
} from "@/schemas/youtube/youtube-schema";

export type VideoPrivacy = z.infer<typeof videoPrivacySchema>;
export type VideoDetails = z.infer<typeof videoDetailsSchema>;
export type YouTubeChannel = z.infer<typeof youTubeChannelSchema>;
export type YouTubeLink = z.infer<typeof youTubeLinkSchema>;
export type YouTubeVideo = z.infer<typeof youTubeVideoSchema>;
export type YouTubeThumbnail = z.infer<typeof youTubeThumbnailSchema>;
export type YouTubeUpload = z.infer<typeof youTubeUploadSchema>;
export type RenderedVideo = z.infer<typeof renderedVideoSchema>;

/** True while the game works on the upload, including while it stands back or waits. */
export function uploadRunning(upload: Pick<YouTubeUpload, "state"> | null | undefined): boolean {
  return (
    upload?.state === "preparing" ||
    upload?.state === "uploading" ||
    upload?.state === "paused" ||
    upload?.state === "waiting" ||
    upload?.state === "finishing"
  );
}

/** 0 to 100, rounded down so that it only says 100 when everything has left. */
export function uploadPercent(
  upload: Pick<YouTubeUpload, "uploadedBytes" | "totalBytes" | "state">,
): number {
  if (upload.state === "completed" || upload.state === "finishing") return 100;
  if (upload.totalBytes <= 0) return 0;
  return Math.min(100, Math.floor((upload.uploadedBytes / upload.totalBytes) * 100));
}

/** Seconds left at the current speed, or null while there is no telling. */
export function uploadSecondsLeft(
  upload: Pick<YouTubeUpload, "uploadedBytes" | "totalBytes" | "bytesPerSecond">,
): number | null {
  if (!upload.bytesPerSecond) return null;
  return Math.ceil((upload.totalBytes - upload.uploadedBytes) / upload.bytesPerSecond);
}
