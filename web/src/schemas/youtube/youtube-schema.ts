import { z } from "zod";

export const videoPrivacySchema = z.enum(["public", "unlisted", "private"]);

export const youTubeChannelSchema = z.object({
  id: z.string(),
  title: z.string(),
  handle: z.string().nullable(),
  avatarUrl: z.string().nullable(),
});

export const youTubeLinkSchema = z
  .object({
    /** False when this TUFReplay build cannot upload at all. */
    available: z.boolean(),
    status: z.enum(["unlinked", "linking", "linked", "expired", "unlinking"]),
    /** While linking, the channel that stays linked until another one takes its place. */
    channel: youTubeChannelSchema.nullable(),
    errorCode: z.string().nullable(),
    message: z.string().nullable(),
  })
  .transform((link) => {
    // Older mods could report a link without identifying where the video would go.
    if (link.status === "linked" && (!link.channel?.id.trim() || !link.channel.title.trim()))
      return { ...link, status: "expired" as const, channel: null };
    return link;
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

export const youTubeThumbnailSchema = z.object({
  state: z.enum(["waiting", "sending", "set", "failed"]),
  errorCode: z.string().nullable(),
  message: z.string().nullable(),
});

export const youTubeUploadSchema = z.object({
  uploadId: z.string(),
  runId: z.string(),
  /** What the page called the run's level when the upload started. */
  levelName: z.string(),
  details: videoDetailsSchema,
  /** Null when YouTube picks a picture itself. */
  thumbnail: youTubeThumbnailSchema.nullable(),
  state: z.enum([
    "preparing",
    "uploading",
    "paused",
    "waiting",
    /** The video is on YouTube and its thumbnail follows. */
    "finishing",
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
  frameRate: z.number().int().positive().nullable(),
  renderedAtUtc: z.string(),
});
