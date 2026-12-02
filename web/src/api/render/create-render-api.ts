import { callRecorder, decodeRecorder } from "@/api/recorder-call";
import type { RenderApi } from "@/api/render/render-api";
import { orbitVersionCompatibility } from "@/models/render/orbit-version";
import { proResNames } from "@/models/render/render-choices";
import {
  defaultRenderOptions,
  type RenderJob,
  type RenderOptions,
  type RenderSettings,
  renderJobFinished,
} from "@/models/render/render-model";
import type { LocalAppChannels } from "@/ports/local-message-peer";
import {
  renderJobSchema,
  renderOptionsSchema,
  renderSettingsSchema,
} from "@/schemas/render/render-schema";
import { ApiError } from "@/shared/errors/api-error";

function toRenderRequest(options: RenderOptions) {
  return {
    outputDirectory: options.outputDirectory,
    width: options.width,
    height: options.height,
    videoFps: options.videoFps,
    targetFps: options.simulationFps,
    bitrateKbps: options.bitrateKbps,
    videoCodec: options.videoCodec,
    bitDepth: options.bitDepth,
    // OrbitRender's profile name; the profile replaces bitrate and bit depth for ProRes.
    ...(options.videoCodec === "ProRes"
      ? { proResProfile: proResNames[options.proResProfile] }
      : {}),
    captureAudio: options.captureAudio,
    audioGainDb: options.audioGainDb,
    endDelaySeconds: options.endDelaySeconds,
    ...(options.clearScreenLimitSeconds === null
      ? {}
      : { clearScreenLimitSeconds: options.clearScreenLimitSeconds }),
    bgaMode: options.bgaMode,
    showPlanetRings: options.showPlanetRings,
    showSongTitle: options.showSongTitle,
    showCountdown: options.showCountdown,
    showResultText: options.showResultText,
    showHitJudgments: options.showHitJudgments,
    includeWebcam: options.includeWebcam,
    includeMicrophone: options.includeMicrophone,
  };
}

function synthSettings(): RenderSettings {
  return {
    defaults: defaultRenderOptions,
    outputDirectory: "",
    capabilities: {
      codecs: ["H264", "H265", "VP9", "AV1", "ProRes"],
      encoders: ["Auto", "Software", "NvidiaNvenc", "IntelQsv", "AmdAmf"],
      bitDepths: [8, 10],
      proResProfiles: ["HQ"],
      pixelFormats: ["auto"],
    },
  };
}

function unavailableHealth() {
  return {
    available: false,
    version: "",
    schemaVersion: 1 as const,
    busy: false,
    dmNoteConfigured: false,
    orbitAvailable: false,
    takesBitrateKbps: false,
  };
}

export function createRenderApi(clients: LocalAppChannels): RenderApi {
  const readRendererState = async () =>
    (await callRecorder(clients, (mod) => mod.readDownloadsState())).renderer;
  const readJob = async (): Promise<RenderJob | null> => {
    const value = await callRecorder(clients, (mod) => mod.readRenderState());
    return value ? decodeRecorder(renderJobSchema, value) : null;
  };
  return {
    readRenderVideo: (jobId) => callRecorder(clients, (mod) => mod.readRenderVideo({ jobId })),
    openRenderFile: (jobId) => callRecorder(clients, (mod) => mod.openRenderFile({ jobId })),
    revealRenderFile: (jobId) => callRecorder(clients, (mod) => mod.revealRenderFile({ jobId })),
    async getHealth() {
      let renderer: Awaited<ReturnType<typeof readRendererState>>;
      try {
        renderer = await readRendererState();
      } catch {
        return unavailableHealth();
      }
      const job = await readJob().catch(() => null);
      const compatibility = orbitVersionCompatibility(renderer.version);
      return {
        available: true,
        version: renderer.version ?? "",
        schemaVersion: 1 as const,
        busy: job ? !renderJobFinished(job) : false,
        dmNoteConfigured: false,
        orbitAvailable: renderer.status === "ready" && compatibility === "supported",
        takesBitrateKbps: renderer.takesBitrateKbps === true,
      };
    },
    getSettings: async () => renderSettingsSchema.parse(synthSettings()),
    updateSettings: async () => renderSettingsSchema.parse(synthSettings()),
    chooseOutputDirectory: async () => ({
      selectionId: "",
      pending: false,
      outputDirectory: await callRecorder(clients, (mod) => mod.chooseRenderOutputDirectory(), {
        timeoutMs: 300_000,
      }),
    }),
    cancelOutputDirectorySelection: async () => ({ cancelled: true }),
    openOutputDirectory: async () => ({ opened: false }),
    async startRender(runId, options, levelPath) {
      const validated = renderOptionsSchema.parse(options);
      return decodeRecorder(
        renderJobSchema,
        await callRecorder(clients, (mod) =>
          mod.startRender({
            runId,
            ...(levelPath ? { levelPath } : {}),
            options: toRenderRequest(validated),
          }),
        ),
      );
    },
    readRenderState: readJob,
    async cancelRender(jobId) {
      return decodeRecorder(
        renderJobSchema,
        await callRecorder(clients, (mod) => mod.cancelRender({ jobId })),
      );
    },
    async prepareDownload() {
      throw new ApiError("Downloads are not used by the OrbitRender integration.", {
        kind: "domain",
        code: "download_unavailable",
      });
    },
  };
}
