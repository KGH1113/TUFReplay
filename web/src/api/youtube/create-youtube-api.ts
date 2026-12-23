import { callRecorder, decodeRecorder } from "@/api/recorder-call";
import type { YouTubeApi } from "@/api/youtube/youtube-api";
import type { LocalAppChannels } from "@/ports/local-message-peer";
import {
  renderedVideoSchema,
  youTubeLinkSchema,
  youTubeUploadSchema,
} from "@/schemas/youtube/youtube-schema";

/** The game reads a message in small steps that add up, so a large one could crash it. */
const pieceBytes = 48 * 1024;

export function createYouTubeApi(clients: LocalAppChannels): YouTubeApi {
  const link = async (call: Parameters<typeof callRecorder<unknown>>[1]) =>
    decodeRecorder(youTubeLinkSchema, await callRecorder(clients, call));
  const upload = async (call: Parameters<typeof callRecorder<unknown>>[1]) =>
    decodeRecorder(youTubeUploadSchema, await callRecorder(clients, call));
  return {
    async readRenderedVideo(runId) {
      const video = await callRecorder(clients, (mod) => mod.readRenderedVideo({ runId }));
      return video ? decodeRecorder(renderedVideoSchema, video) : null;
    },
    openRenderedVideo: (runId) =>
      callRecorder(clients, (mod) => mod.readRenderedVideoFile({ runId })),
    revealRenderedVideo: (runId) =>
      callRecorder(clients, (mod) => mod.revealRenderedVideo({ runId })),
    readLink: () => link((mod) => mod.readYouTubeLink()),
    startLink: () => link((mod) => mod.startYouTubeLink()),
    cancelLink: () => link((mod) => mod.cancelYouTubeLink()),
    unlink: () => link((mod) => mod.unlinkYouTube()),
    async readUpload() {
      const last = await callRecorder(clients, (mod) => mod.readYouTubeUpload());
      return last ? decodeRecorder(youTubeUploadSchema, last) : null;
    },
    async startUpload(runId, levelName, details, thumbnail) {
      const thumbnailId = thumbnail && crypto.randomUUID();
      if (thumbnail && thumbnailId) {
        const picture = new Uint8Array(await thumbnail.arrayBuffer());
        for (let offset = 0; offset < picture.length; offset += pieceBytes) {
          const data = toBase64(picture.subarray(offset, offset + pieceBytes));
          await callRecorder(clients, (mod) =>
            mod.sendYouTubeThumbnail({ thumbnailId, offset, data }),
          );
        }
      }
      return upload((mod) => mod.startYouTubeUpload({ runId, levelName, details, thumbnailId }));
    },
    resumeUpload: (uploadId) => upload((mod) => mod.resumeYouTubeUpload({ uploadId })),
    cancelUpload: (uploadId) => upload((mod) => mod.cancelYouTubeUpload({ uploadId })),
    async readThumbnail(uploadId) {
      const file = await callRecorder(clients, (mod) => mod.readYouTubeThumbnail({ uploadId }));
      return file ? await new Response(file.stream()).blob() : null;
    },
    retryThumbnail: (uploadId) => upload((mod) => mod.retryYouTubeThumbnail({ uploadId })),
  };
}

function toBase64(bytes: Uint8Array) {
  return btoa(Array.from(bytes, (byte) => String.fromCharCode(byte)).join(""));
}
