import type { ActivityApi } from "@/api/activity/activity-api";
import type { AppEvents } from "@/api/app-events";
import type { CalibrationApi } from "@/api/calibration/calibration-api";
import type { DownloadsApi } from "@/api/downloads/downloads-api";
import type { GameIconApi } from "@/api/game-icons/game-icon-api";
import type { HealthApi } from "@/api/health/health-api";
import type { MicrophoneApi } from "@/api/microphone/microphone-api";
import type { RenderApi } from "@/api/render/render-api";
import type { ReplayApi } from "@/api/replay/replay-api";
import type { RunApi } from "@/api/run/run-api";
import type { WebcamApi } from "@/api/webcam/webcam-api";
import type { YouTubeApi } from "@/api/youtube/youtube-api";

export interface ConnectionApi {
  /** Looks for the game now; the result arrives through the connection events. */
  check(): void;
}

export interface AppApi {
  events: AppEvents;
  /** Missing in mock mode, which has no game connection. */
  connection?: ConnectionApi;
  health: HealthApi;
  activity: ActivityApi;
  run: RunApi;
  replay: ReplayApi;
  microphone: MicrophoneApi;
  calibration: CalibrationApi;
  webcam: WebcamApi;
  render?: RenderApi;
  downloads?: DownloadsApi;
  youTube?: YouTubeApi;
  /** Missing in mock mode, where the run flags use TUFReplay's own icons. */
  gameIcons?: GameIconApi;
}
