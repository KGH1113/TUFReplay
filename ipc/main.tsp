import "@adofai-ipc/typespec";

@ipc.mod("tuf-replay")
namespace ReplayApi {
  model Health {
    ok: boolean; mod: "TUFReplay"; modVersion: string; protocolVersion: int32;
    serverVersion: int32; buildFlavor: "standard" | "auto-submission";
    autoSubmissionProtocolVersion: int32; replayEngineId: string; replayFormatVersion: int32;
  }
  model AppSession {
    id: string; startedAtUtc: string; endedAtUtc: string | null;
    recorderTimeZoneId: string | null; recorderUtcOffsetMinutes: int32;
    levelSessions: LevelSession[];
  }
  model LevelSession {
    id: string; logicalLevelId: string; levelGroupId: string; appSessionId: string;
    tufLevelId: int32 | null; relativeLevelPath: string | null;
    song: string | null; author: string | null; artist: string | null;
    openedAtUtc: string; closedAtUtc: string | null; floorCount: int32; runCount: int32;
    clearRunCount: int32; noFailRunCount: int32; firstStartTile: int32 | null;
    lastStartTile: int32 | null; chartAvailable: boolean;
    lockedRunCount: int32; lockedClearRunCount: int32;
  }
  model LogicalLevel {
    id: string; tufLevelId: int32 | null; relativeLevelPath: string | null;
    song: string | null; author: string | null; artist: string | null;
    firstSeenAtUtc: string; lastSeenAtUtc: string; floorCount: int32; visitCount: int32;
    runCount: int32; clearRunCount: int32; noFailRunCount: int32;
    firstStartTile: int32 | null; lastStartTile: int32 | null; chartAvailable: boolean;
  }
  model JudgmentCounts {
    overload: int32; tooEarly: int32; early: int32; earlyPerfect: int32;
    perfect: int32; perfectMinus: int32; xPerfect: int32; perfectPlus: int32;
    latePerfect: int32; late: int32; tooLate: int32; miss: int32;
  }
  model Run {
    id: string; levelSessionId: string; tufLevelId: int32 | null; runIndex: int32;
    startedAtUtc: string; endedAtUtc: string | null; floorCount: int32;
    startTile: int32; lastTile: int32 | null; result: string; noFailMode: boolean;
    gameplayStartSongPosition: float64 | null; levelPitchPercent: int32 | null;
    effectivePitch: float64 | null; xAccuracy: float64 | null;
    judgmentDifficulty: "Lenient" | "Normal" | "Strict" | null;
    judgmentSystem: "Legacy" | "ModernClassic" | "ModernCompetitive";
    judgmentCounts: JudgmentCounts; inputCount: int32; hitContextCount: int32;
    // SQLite BLOB lengths and bounded recording lengths are exact safe integers.
    inputBytes: safeint; hitContextBytes: safeint; hasMicrophoneRecording: boolean;
    microphoneRecordingBytes: safeint; microphoneDurationSeconds: float64 | null;
    microphoneSampleRate: int32 | null; microphoneChannels: int32 | null;
    microphoneRecordingPermanent: boolean; microphoneRecordingExpiresAtUtc: string | null;
    hasCameraRecording: boolean; cameraRecordingBytes: safeint;
    cameraRecordingPermanent: boolean; cameraRecordingExpiresAtUtc: string | null;
    replayPlayable: boolean; replayUnavailableReason: string | null; locked: boolean;
    /** The video last made from this run is still on this computer. */
    hasRenderedVideo: boolean;
    /** Where TUFReplay uploaded this run, or null. */
    youTubeVideo: YouTubeVideo | null;
  }
  model Chart { levelSessionId: string; floorCount: int32; file: ipc.File; }
  // Non-perfect judgments of a run over its timeline, the marks the in-game replay timeline shows
  // apart from Perfect, Perfect-, X-Perfect and Perfect+. Times are milliseconds from the start.
  model RunJudgmentTimeline {
    runId: string; durationMs: int32; timesMs: int32[];
    kinds: ("Overload" | "TooEarly" | "Early" | "EarlyPerfect" | "LatePerfect" | "Late" | "TooLate" | "Miss")[];
  }
  // A run-flag icon copied from the running game as a PNG, so the companion never hosts ADOFAI's art.
  model GameIcon { file: ipc.File; }
  model LegacyReplayStatus { hasLegacyReplays: boolean; }
  model DeleteResult { runId: string; deleted: boolean; }
  model RetainResult { runId: string; permanent: boolean; }
  model LockResult { runId: string; locked: boolean; }
  model RunBatchDeleteResult { deletedRunCount: int32; keptLockedRunCount: int32; keptInUseRunCount: int32; }
  model ActivityChanged { revision: safeint; runId: string | null; }
  model ReplayState {
    operationId: string | null; runId: string | null;
    state: "idle" | "preparing" | "opening_level" | "waiting_for_focus" | "starting" | "playing" | "returning_to_editor" | "completed" | "cancelled" | "error";
    errorCode: string | null; message: string | null;
  }
  model LevelFileResult {
    operationId: string | null; runId: string | null;
    outcome: "picking" | "selected" | "mismatch" | "cancelled" | "error";
    levelPath: string | null; errorCode: string | null; message: string | null;
  }
  model MicrophoneDevice { id: string; name: string; minFrequency: int32; maxFrequency: int32; bluetooth: boolean; }
  model MicrophoneDevices {
    enabled: boolean; toggleLocked: boolean; devices: MicrophoneDevice[]; defaultDeviceBluetooth: boolean;
    selectedDeviceId: string | null; microphoneOffsetMs: int32;
  }
  model MicrophoneTiming { microphoneOffsetMs: int32; }
  model CalibrationState {
    operationId: string | null;
    state: "idle" | "arming" | "opening_level" | "waiting_for_run" | "recording" | "processing" | "editing" | "preview_starting" | "preview_playing" | "error";
    errorCode: string | null; message: string | null; durationMs: float64;
    playbackPositionMs: float64; resultRevision: int32;
    microphoneOffsetMs: int32;
  }
  model CalibrationResult {
    operationId: string; revision: int32; durationMs: float64;
    gameWaveform: float64[]; songWaveform: float64[]; microphoneWaveform: float64[];
  }
  model WebcamDevice { id: string; name: string; }
  model WebcamCrop { x: float64; y: float64; width: float64; height: float64; }
  model CropPatch { x: float64; y: float64; width: float64; height: float64; }
  model WebcamState {
    supported: boolean; backend: "avfoundation" | "ffmpeg" | "unsupported";
    enabled: boolean; captureLocked: boolean;
    status: "off" | "warming" | "ready" | "recording" | "saving" | "error";
    error: string | null; devices: WebcamDevice[]; selectedDeviceId: string | null;
    quality: "compact" | "balanced" | "quality"; offsetMs: int32; recordingLimitMb: int32;
    retentionDays: int32; playbackVisible: boolean; liveVisible: boolean;
    mirror: boolean; flipVertical: boolean; overlayX: float64; overlayY: float64;
    overlayWidth: float64; crop: WebcamCrop;
  }
  model WebcamSettings {
    enabled?: boolean; deviceId?: string | null; quality?: "compact" | "balanced" | "quality";
    offsetMs?: int32; recordingLimitMb?: int32; retentionDays?: int32;
    playbackVisible?: boolean; liveVisible?: boolean; mirror?: boolean;
    flipVertical?: boolean; overlayX?: float64; overlayY?: float64;
    overlayWidth?: float64; crop?: CropPatch;
  }
  model WebcamPreview { width: int32; height: int32; file: ipc.File; }
  model FfmpegState {
    status: string; platform: string | null; source: string | null;
    installationDirectory: string | null; path: string | null; error: string | null;
    downloadedBytes: safeint; totalBytes: safeint | null; available: boolean; busy: boolean;
  }
  model RendererState {
    status: string; source: string | null; installationDirectory: string | null;
    version: string | null; error: string | null; errorCode: string | null;
    downloadedBytes: safeint; totalBytes: safeint | null;
    /** The loaded OrbitRender takes the bitrate in Kbps; otherwise it rounds to whole Mbps. */
    takesBitrateKbps: boolean;
  }
  model DownloadsState { renderer: RendererState; ffmpeg: FfmpegState; cameraNeedsFfmpeg: boolean; }
  model RenderErrorDetails { field: string | null; line: int32 | null; file: string | null; }
  model RenderRequest {
    outputDirectory?: string;
    width: int32; height: int32; videoFps: int32; targetFps: int32;
    /** 1,000 to 200,000. */
    bitrateKbps: int32; videoCodec: string; bitDepth: int32;
    /** OrbitRender's ProRes profile name; only sent with ProRes. */
    proResProfile?: string;
    captureAudio: boolean; audioGainDb: float64; endDelaySeconds: float64;
    clearScreenLimitSeconds?: int32;
    bgaMode: boolean; showPlanetRings: boolean; showSongTitle: boolean;
    showCountdown: boolean; showResultText: boolean; showHitJudgments: boolean;
    includeWebcam: boolean; includeMicrophone: boolean;
  }
  model RenderJobState {
    jobId: string; runId: string;
    state: "exporting" | "preparing" | "rendering" | "compositing" | "completed" | "failed" | "cancelled";
    stage: string | null; progress: float64;
    outputFile: string | null; warnings: string[];
    waitingForGameFocus: boolean;
    errorCode: string | null; errorMessage: string | null; errorDetails: RenderErrorDetails | null;
  }

  model RenderedVideo {
    runId: string; fileName: string; directory: string; sizeBytes: safeint;
    width: int32; height: int32;
    /** Null for a video from before TUFReplay kept it. */
    frameRate: int32 | null;
    renderedAtUtc: string;
  }
  // YouTube upload. Google's tokens stay in the mod: the companion only sees whose channel it is.
  model YouTubeChannel { id: string; title: string; handle: string | null; avatarUrl: string | null; }
  model YouTubeLinkState {
    /** False in a build without a Google OAuth client ID. */
    available: boolean;
    /**
     * "expired": Google no longer accepts the link, so the channel has to be linked again.
     * "linking" with a channel: that one stays linked until another one takes its place.
     */
    status: "unlinked" | "linking" | "linked" | "expired" | "unlinking";
    /** Null while unlinked, and when the person did not let TUFReplay see the channel. */
    channel: YouTubeChannel | null;
    errorCode: string | null; message: string | null;
  }
  model YouTubeVideo {
    videoId: string; url: string; title: string;
    /** What YouTube applied, which can differ from what was asked for. */
    privacy: "public" | "unlisted" | "private";
    channelTitle: string | null; uploadedAtUtc: string;
  }
  model YouTubeVideoDetails {
    title: string; description: string; tags: string[]; categoryId: string;
    privacy: "public" | "unlisted" | "private"; madeForKids: boolean;
  }
  /** The picture a person chose for the video. The video does not depend on it. */
  model YouTubeThumbnailState {
    /** "waiting" for the video, "sending", on YouTube ("set"), or "failed". */
    state: "waiting" | "sending" | "set" | "failed";
    errorCode: string | null; message: string | null;
  }
  model YouTubeUploadState {
    uploadId: string; runId: string;
    /** What the companion calls the run's level, for showing the upload away from its run. */
    levelName: string;
    details: YouTubeVideoDetails;
    /** Null when YouTube picks a picture itself. */
    thumbnail: YouTubeThumbnailState | null;
    /**
     * "paused": waits while ADOFAI judges input. "waiting": the connection is down and is tried
     * again. "finishing": the video is on YouTube and its thumbnail follows. "interrupted": stopped
     * before the end, such as by closing the game.
     */
    state: "preparing" | "uploading" | "paused" | "waiting" | "finishing" | "interrupted" | "completed" | "failed" | "cancelled";
    uploadedBytes: safeint; totalBytes: safeint; bytesPerSecond: float64 | null;
    /** Known as soon as YouTube has the whole video. */
    video: YouTubeVideo | null;
    errorCode: string | null; message: string | null;
    /** resumeYouTubeUpload can continue it with the same video and details. */
    canResume: boolean;
  }

  op readHealth(): Health;
  op listAppSessions(offset?: int32, limit?: int32): AppSession[];
  op readLegacyReplayStatus(): LegacyReplayStatus;
  op readLevelSession(id: string): LevelSession;
  op listLevelSessionRuns(id: string, offset?: int32, limit?: int32): Run[];
  op readLevelSessionChart(id: string): Chart;
  op readLogicalLevel(id: string): LogicalLevel;
  op listLogicalLevelRuns(id: string, appSessionIds: string[], offset?: int32, limit?: int32): Run[];
  op readLogicalLevelChart(id: string): Chart;
  op readRunJudgmentTimelines(runIds: string[]): RunJudgmentTimeline[];
  op readGameIcon(icon: "lenientBullseye" | "normalBullseye" | "strictBullseye" | "noFail"): GameIcon | null;
  op removeRun(runId: string): DeleteResult;
  op removeAppSessionRuns(appSessionIds: string[], keepClears: boolean): RunBatchDeleteResult;
  op changeRunLock(runId: string, locked: boolean): LockResult;
  op removeMicrophoneRecording(runId: string): DeleteResult;
  op retainMicrophoneRecording(runId: string): RetainResult;
  op exportMicrophoneRecording(runId: string): ipc.File;
  op removeCameraRecording(runId: string): DeleteResult;
  op retainCameraRecording(runId: string): RetainResult;
  op exportCameraRecording(runId: string): ipc.File;
  op startReplay(runId: string, levelPath?: string | null): ReplayState;
  op readReplayState(): ReplayState;
  op chooseLevelFile(runId: string, purpose?: "replay" | "render"): LevelFileResult;
  op chooseRenderOutputDirectory(): string | null;
  op readRenderVideo(jobId: string): ipc.File;
  op openRenderFile(jobId: string): boolean;
  op revealRenderFile(jobId: string): boolean;
  op refreshMicrophoneDevices(): MicrophoneDevices;
  op changeMicrophoneAccess(enabled: boolean): MicrophoneDevices;
  op chooseMicrophoneDevice(deviceId: string | null): MicrophoneDevices;
  op changeMicrophoneOffset(offsetMs: int32): MicrophoneTiming;
  op startCalibration(): CalibrationState;
  op readCalibrationState(operationId: string): CalibrationState;
  op readCalibrationResult(operationId: string, revision?: int32): CalibrationResult;
  op startCalibrationPreview(operationId: string): CalibrationState;
  op stopCalibrationPreview(operationId: string): CalibrationState;
  op changeCalibrationOffset(operationId: string, offsetMs: int32): CalibrationState;
  op closeCalibration(operationId: string): CalibrationState;
  op refreshWebcamState(refreshDevices?: boolean): WebcamState;
  op changeWebcamSettings(settings: WebcamSettings): WebcamState;
  op readWebcamPreview(deviceId: string | null): WebcamPreview | null;
  op readFfmpegState(): FfmpegState;
  op requestFfmpeg(): FfmpegState;
  op confirmFfmpeg(): FfmpegState;
  op declineFfmpeg(): FfmpegState;
  op cancelFfmpeg(): FfmpegState;
  op releaseFfmpeg(): FfmpegState;
  op readDownloadsState(): DownloadsState;
  op requestFfmpegDownload(): DownloadsState;
  op confirmFfmpegDownload(): DownloadsState;
  op cancelFfmpegDownload(): DownloadsState;
  op requestRendererDownload(): DownloadsState;
  op confirmRendererDownload(): DownloadsState;
  op cancelRendererDownload(): DownloadsState;
  op startRender(runId: string, options: RenderRequest, levelPath?: string | null): RenderJobState;
  op readRenderState(): RenderJobState | null;
  op cancelRender(jobId: string): RenderJobState;
  op readRenderedVideo(runId: string): RenderedVideo | null;
  op readRenderedVideoFile(runId: string): ipc.File;
  op revealRenderedVideo(runId: string): boolean;
  op readYouTubeLink(): YouTubeLinkState;
  op startYouTubeLink(): YouTubeLinkState;
  op cancelYouTubeLink(): YouTubeLinkState;
  op unlinkYouTube(): YouTubeLinkState;
  /**
   * Hands over a thumbnail, a JPEG or PNG, before the upload that uses it. It comes in order and in
   * small Base64 pieces: the IPC runtime cannot take a large message without risking the game.
   */
  op sendYouTubeThumbnail(thumbnailId: string, offset: int32, data: string): void;
  op startYouTubeUpload(
    runId: string, levelName: string, details: YouTubeVideoDetails, thumbnailId?: string | null
  ): YouTubeUploadState;
  op readYouTubeUpload(): YouTubeUploadState | null;
  op resumeYouTubeUpload(uploadId: string): YouTubeUploadState;
  op cancelYouTubeUpload(uploadId: string): YouTubeUploadState;
  /** The picture of the last upload, or null when it has none. */
  op readYouTubeThumbnail(uploadId: string): ipc.File | null;
  /** Sends only the picture again, for a video that is on YouTube without it. */
  op retryYouTubeThumbnail(uploadId: string): YouTubeUploadState;

  @ipc.app
  interface Companion {
    healthSnapshot(value: Health): void;
    activityChanged(value: ActivityChanged): void;
    replayStateChanged(value: ReplayState): void;
    microphoneDevicesChanged(value: MicrophoneDevices): void;
    microphoneTimingChanged(value: MicrophoneTiming): void;
    calibrationStateChanged(value: CalibrationState): void;
    webcamStateChanged(value: WebcamState): void;
    ffmpegStateChanged(value: FfmpegState): void;
    downloadsStateChanged(value: DownloadsState): void;
    renderStateChanged(value: RenderJobState): void;
    youTubeLinkChanged(value: YouTubeLinkState): void;
    youTubeUploadChanged(value: YouTubeUploadState): void;
  }
}
