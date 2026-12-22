import type {
  RenderedVideo,
  VideoDetails,
  YouTubeLink,
  YouTubeUpload,
} from "@/models/youtube/youtube-model";
import type { TransferredFile } from "@/ports/received-file";

export interface YouTubeApi {
  /** The video last made from the run, or null when there is none on the computer running ADOFAI. */
  readRenderedVideo(runId: string): Promise<RenderedVideo | null>;
  openRenderedVideo(runId: string): Promise<TransferredFile>;
  /** Shows the run's video in its folder, on the computer running ADOFAI. */
  revealRenderedVideo(runId: string): Promise<boolean>;
  readLink(): Promise<YouTubeLink>;
  /**
   * Opens Google's page in the browser. While one is open, opens the same page again. A linked
   * channel stays linked until another one takes its place.
   */
  startLink(): Promise<YouTubeLink>;
  cancelLink(): Promise<YouTubeLink>;
  unlink(): Promise<YouTubeLink>;
  /** The upload that is running, or the last one. */
  readUpload(): Promise<YouTubeUpload | null>;
  startUpload(runId: string, levelName: string, details: VideoDetails): Promise<YouTubeUpload>;
  resumeUpload(uploadId: string): Promise<YouTubeUpload>;
  cancelUpload(uploadId: string): Promise<YouTubeUpload>;
}
