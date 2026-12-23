import type { AppApi } from "@/api/app-api";
import { createAppEventSource } from "@/application/event-source";
import { createActivityWireFixture } from "@/mocks/activity/activity-api-fixture";
import { createDownloadsApiMock } from "@/mocks/downloads/create-downloads-api-mock";
import { createRenderApiMock } from "@/mocks/render/create-render-api-mock";
import { createReplayApiMock } from "@/mocks/replay/replay-api-mock";
import { createWebcamApiMock } from "@/mocks/webcam/create-webcam-api-mock";
import { mockCameraRecording } from "@/mocks/webcam/mock-camera-recording";
import { createYouTubeApiMock } from "@/mocks/youtube/create-youtube-api-mock";
import {
  mapActivityChart,
  mapActivityRun,
  mapAppSession,
  mapLogicalLevel,
} from "@/models/activity/activity-model";
import { mapCalibrationResult, mapCalibrationStatus } from "@/models/calibration/calibration-model";
import { mapHealth } from "@/models/health/health-model";
import {
  mapMicrophoneDevicesState,
  mapMicrophoneTimingSettings,
} from "@/models/microphone/microphone-model";
import type { TransferredFile } from "@/ports/received-file";
import {
  activityChartDtoSchema,
  activityRunDtoSchema,
  appSessionDtoSchema,
  legacyReplayStatusDtoSchema,
  logicalLevelDtoSchema,
} from "@/schemas/activity/activity-schema";
import {
  calibrationResultDtoSchema,
  calibrationStatusDtoSchema,
} from "@/schemas/calibration/calibration-schema";
import { healthDtoSchema } from "@/schemas/health/health-schema";
import {
  microphoneDevicesStateDtoSchema,
  microphoneTimingSettingsDtoSchema,
} from "@/schemas/microphone/microphone-schema";

export function createMockApi(): AppApi {
  const fixture = createActivityWireFixture();
  const source = createAppEventSource();
  let activityRevision = 0;
  const render = createRenderApiMock(source.emit, (runId) => {
    fixture.setRenderedVideo(runId);
    source.emit("activity.changed", { revision: ++activityRevision, runId });
  });
  return {
    events: source.events,
    health: {
      async get() {
        return mapHealth(healthDtoSchema.parse(await fixture.health()));
      },
    },
    activity: {
      async getLegacyReplayStatus() {
        const status = legacyReplayStatusDtoSchema.parse(await fixture.getLegacyReplayStatus());
        return { hasLegacyReplays: status.HasLegacyReplays };
      },
      async listAppSessions(offset, limit) {
        return (await fixture.listAppSessions(offset, limit)).map((item) =>
          mapAppSession(appSessionDtoSchema.parse(item)),
        );
      },
      async listAllAppSessions(onPage) {
        return (
          await fixture.listAllAppSessions((items) => {
            onPage?.(items.map((item) => mapAppSession(appSessionDtoSchema.parse(item))));
          })
        ).map((item) => mapAppSession(appSessionDtoSchema.parse(item)));
      },
      async getLogicalLevel(id) {
        return mapLogicalLevel(logicalLevelDtoSchema.parse(await fixture.getLogicalLevel(id)));
      },
      async listLogicalLevelRuns(id, appSessionIds, onPage) {
        return (
          await fixture.listAllLogicalLevelRuns(id, appSessionIds, (items) => {
            onPage?.(items.map((item) => mapActivityRun(activityRunDtoSchema.parse(item))));
          })
        ).map((item) => mapActivityRun(activityRunDtoSchema.parse(item)));
      },
      async getLogicalLevelChart(id) {
        return mapActivityChart(
          activityChartDtoSchema.parse(await fixture.getLogicalLevelChart(id)),
        );
      },
    },
    run: {
      async loadJudgmentTimeline(runId) {
        return fixture.judgmentTimelines([runId])[0] ?? null;
      },
      async prepareCameraRecordingDownload(runId) {
        fixture.assertCameraRecording(runId);
        return mockRecordingDownload(mockCameraRecording(), `tufreplay-${runId}-camera.mp4`);
      },
      async deleteCameraRecording(runId) {
        const result = await fixture.deleteCameraRecording(runId);
        return { runId: result.RunId, changed: result.Deleted };
      },
      async keepCameraRecording(runId) {
        const result = await fixture.keepCameraRecording(runId);
        return { runId: result.RunId, changed: result.Permanent };
      },
      async prepareMicrophoneRecordingDownload(runId) {
        const header = new Uint8Array(44);
        const view = new DataView(header.buffer);
        const writeText = (offset: number, value: string) => {
          for (let index = 0; index < value.length; index++)
            header[offset + index] = value.charCodeAt(index);
        };
        writeText(0, "RIFF");
        view.setUint32(4, 36, true);
        writeText(8, "WAVEfmt ");
        view.setUint32(16, 16, true);
        view.setUint16(20, 1, true);
        view.setUint16(22, 1, true);
        view.setUint32(24, 48_000, true);
        view.setUint32(28, 96_000, true);
        view.setUint16(32, 2, true);
        view.setUint16(34, 16, true);
        writeText(36, "data");
        return mockRecordingDownload(
          new Blob([header], { type: "audio/wav" }),
          `tufreplay-${runId}-microphone.wav`,
        );
      },
      async deleteRun(runId) {
        const result = await fixture.deleteRun(runId);
        return { runId: result.RunId, changed: result.Deleted };
      },
      async deleteMicrophoneRecording(runId) {
        const result = await fixture.deleteMicrophoneRecording(runId);
        return { runId: result.RunId, changed: result.Deleted };
      },
      async keepMicrophoneRecording(runId) {
        const result = await fixture.keepMicrophoneRecording(runId);
        return { runId: result.RunId, changed: result.Permanent };
      },
      async setRunLocked(runId, locked) {
        const result = await fixture.changeRunLock(runId, locked);
        source.emit("activity.changed", { revision: ++activityRevision, runId });
        return { runId: result.RunId, locked: result.Locked };
      },
      async deleteAppSessionRuns(appSessionIds, keepClears) {
        const result = await fixture.deleteAppSessionRuns(appSessionIds, keepClears);
        source.emit("activity.changed", { revision: ++activityRevision, runId: null });
        return {
          deletedRunCount: result.DeletedRunCount,
          keptLockedRunCount: result.KeptLockedRunCount,
          keptInUseRunCount: result.KeptInUseRunCount,
        };
      },
    },
    replay: createReplayApiMock((status) => source.emit("replay.changed", status)),
    webcam: createWebcamApiMock((state) => {
      source.emit("webcam.changed", state);
      if (fixture.setCameraRetentionDays(state.retentionDays))
        source.emit("activity.changed", { revision: ++activityRevision, runId: null });
    }),
    downloads: createDownloadsApiMock((state) => source.emit("downloads.changed", state)),
    render,
    youTube: createYouTubeApiMock({
      linkChanged: (link) => source.emit("youtube-link.changed", link),
      uploadChanged: (upload) => source.emit("youtube-upload.changed", upload),
      uploaded: (runId, video) => {
        fixture.setYouTubeVideo(runId, video);
        source.emit("activity.changed", { revision: ++activityRevision, runId });
      },
      hasVideo: fixture.hasRenderedVideo,
      openVideo: () => addressedVideo() ?? render.readRenderVideo("mock-render"),
    }),
    microphone: {
      async getDevices() {
        return mapMicrophoneDevicesState(
          microphoneDevicesStateDtoSchema.parse(await fixture.getMicrophoneDevices()),
        );
      },
      async setEnabled(enabled) {
        return mapMicrophoneDevicesState(
          microphoneDevicesStateDtoSchema.parse(await fixture.setMicrophoneEnabled(enabled)),
        );
      },
      async selectDevice(deviceId) {
        return mapMicrophoneDevicesState(
          microphoneDevicesStateDtoSchema.parse(await fixture.selectMicrophoneDevice(deviceId)),
        );
      },
      async setOffset(offsetMs) {
        return mapMicrophoneTimingSettings(
          microphoneTimingSettingsDtoSchema.parse(await fixture.setMicrophoneOffset(offsetMs)),
        );
      },
    },
    calibration: {
      async start() {
        return mapCalibrationStatus(
          calibrationStatusDtoSchema.parse(await fixture.startMicrophoneCalibration()),
        );
      },
      async getStatus(operationId) {
        return mapCalibrationStatus(
          calibrationStatusDtoSchema.parse(
            await fixture.getMicrophoneCalibrationStatus(operationId),
          ),
        );
      },
      async getResult(operationId, revision) {
        return mapCalibrationResult(
          calibrationResultDtoSchema.parse(
            await fixture.getMicrophoneCalibrationResult(operationId, revision),
          ),
        );
      },
      async playPreview(operationId) {
        return mapCalibrationStatus(
          calibrationStatusDtoSchema.parse(
            await fixture.playMicrophoneCalibrationPreview(operationId),
          ),
        );
      },
      async stopPreview(operationId) {
        return mapCalibrationStatus(
          calibrationStatusDtoSchema.parse(
            await fixture.stopMicrophoneCalibrationPreview(operationId),
          ),
        );
      },
      async setOffset(operationId, offsetMs) {
        return mapCalibrationStatus(
          calibrationStatusDtoSchema.parse(
            await fixture.setMicrophoneCalibrationOffset(operationId, offsetMs),
          ),
        );
      },
      async close(operationId) {
        return mapCalibrationStatus(
          calibrationStatusDtoSchema.parse(await fixture.closeMicrophoneCalibration(operationId)),
        );
      },
    },
  };
}

function mockRecordingDownload(blob: Blob, name: string) {
  let used = false;
  return {
    async download() {
      if (used) throw new Error("Request the recording again before downloading it.");
      used = true;
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = name;
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 60_000);
    },
  };
}

/**
 * `?mock=1&mockVideo=<address>` shows a real video from a local server instead of the two-second
 * sample, streamed like the game does it.
 */
function addressedVideo() {
  const url =
    typeof window === "undefined"
      ? null
      : new URLSearchParams(window.location.search).get("mockVideo");
  if (!url) return null;
  return Promise.resolve<TransferredFile>({
    name: "TUFReplay-mock.mp4",
    type: "video/mp4",
    size: 1,
    stream: () => {
      throw new Error("The mock video is only streamed by its address.");
    },
    open: async () => ({ url, close: async () => {} }),
  });
}
