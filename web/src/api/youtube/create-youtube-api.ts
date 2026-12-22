import { callRecorder, decodeRecorder } from "@/api/recorder-call";
import type { YouTubeApi } from "@/api/youtube/youtube-api";
import type { LocalAppChannels } from "@/ports/local-message-peer";
import {
  renderedVideoSchema,
  youTubeLinkSchema,
  youTubeUploadSchema,
} from "@/schemas/youtube/youtube-schema";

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
    startUpload: (runId, levelName, details) =>
      upload((mod) => mod.startYouTubeUpload({ runId, levelName, details })),
    resumeUpload: (uploadId) => upload((mod) => mod.resumeYouTubeUpload({ uploadId })),
    cancelUpload: (uploadId) => upload((mod) => mod.cancelYouTubeUpload({ uploadId })),
  };
}
