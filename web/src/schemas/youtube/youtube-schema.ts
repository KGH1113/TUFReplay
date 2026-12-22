import { z } from "zod";

export const videoPrivacySchema = z.enum(["public", "unlisted", "private"]);

export const youTubeChannelSchema = z.object({
  id: z.string(),
  title: z.string(),
  handle: z.string().nullable(),
  avatarUrl: z.string().nullable(),
});

export const youTubeLinkSchema = z.object({
  /** False when this TUFReplay build cannot upload at all. */
  available: z.boolean(),
  status: z.enum(["unlinked", "linking", "linked", "expired", "unlinking"]),
  /**
   * Null while unlinked, and when the person kept the channel to themselves on Google's page. While
   * linking, the channel that stays linked until another one takes its place.
   */
  channel: youTubeChannelSchema.nullable(),
  errorCode: z.string().nullable(),
  message: z.string().nullable(),
});

export const youTubeVideoSchema = z.object({
  videoId: z.string(),
  url: z.url({ protocol: /^https$/, hostname: /(^|\.)(youtu\.be|youtube\.com)$/ }),
  title: z.string(),
  /** What YouTube applied, which can differ from what was asked for. */
  privacy: videoPrivacySchema,
  channelTitle: z.string().nullable(),
  uploadedAtUtc: z.string(),
});

export const videoDetailsSchema = z.object({
  title: z.string(),
  description: z.string(),
  tags: z.array(z.string()),
  categoryId: z.string(),
  privacy: videoPrivacySchema,
  madeForKids: z.boolean(),
});

export const youTubeUploadSchema = z.object({
  uploadId: z.string(),
  runId: z.string(),
  /** What the page called the run's level when the upload started. */
  levelName: z.string(),
  details: videoDetailsSchema,
  state: z.enum([
    "preparing",
    "uploading",
    "paused",
    "waiting",
    "interrupted",
    "completed",
    "failed",
    "cancelled",
  ]),
  uploadedBytes: z.number().int().nonnegative(),
  totalBytes: z.number().int().nonnegative(),
  bytesPerSecond: z.number().nonnegative().nullable(),
  video: youTubeVideoSchema.nullable(),
  errorCode: z.string().nullable(),
  message: z.string().nullable(),
  canResume: z.boolean(),
});

export const renderedVideoSchema = z.object({
  runId: z.string(),
  fileName: z.string(),
  directory: z.string(),
  sizeBytes: z.number().int().positive(),
  width: z.number().int().positive(),
  height: z.number().int().positive(),
  renderedAtUtc: z.string(),
});
