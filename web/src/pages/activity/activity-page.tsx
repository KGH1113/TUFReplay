import { useTranslation } from "react-i18next";
import { toast } from "sonner";
import { ActivityEmptyState, MainAreaState } from "@/components/activity/activity-empty-state";
import { AutoSubmissionBuildNotice } from "@/components/activity/auto-submission-build-notice";
import { ConnectionStatePanel } from "@/components/activity/connection-state-panel";
import { LegacyReplayNoticeDialog } from "@/components/activity/legacy-replay-notice-dialog";
import { OfflineBanner } from "@/components/activity/offline-banner";
import { DownloadDialog } from "@/components/downloads/download-dialog";
import { RenderDialog } from "@/components/render/render-dialog";
import { ReplayLevelChoiceDialog } from "@/components/replay/replay-level-choice-dialog";
import { UploadDialog } from "@/components/youtube/upload-dialog";
import { useActivityPageViewModel } from "@/hooks/activity/use-activity-page-view-model";
import { useLegacyReplayNotice } from "@/hooks/activity/use-legacy-replay-notice";
import { useDownloadCenter } from "@/hooks/downloads/use-download-center";
import { useRenderLauncher } from "@/hooks/render/use-render-launcher";
import { useSidebarDrawer } from "@/hooks/shared/use-sidebar-drawer";
import { useYouTube } from "@/hooks/youtube/use-youtube";
import { useYouTubeUploader } from "@/hooks/youtube/use-youtube-uploader";
import { ActivityWorkspace } from "@/sections/activity/activity-workspace";
import { AppSidebar } from "@/sections/activity/app-sidebar";
import { TUFREPLAY_WEB_BUILD } from "@/shared/config/tufreplay-build-info";
import { Toaster } from "@/shared/ui/sonner";
import { TooltipProvider } from "@/shared/ui/tooltip";

export function ActivityPage() {
  const viewModel = useActivityPageViewModel();
  const drawer = useSidebarDrawer();
  const { activity, replay, actions } = viewModel;
  const downloadCenter = useDownloadCenter(activity.status === "online");
  const render = useRenderLauncher(downloadCenter);
  const legacyReplayNotice = useLegacyReplayNotice(activity.status);
  const { t } = useTranslation("activity");
  // An update mismatch stops the connection for this page, so only reloading it reconnects.
  const reconnect = () => {
    if (activity.status === "incompatible") {
      window.location.reload();
      return;
    }
    void actions.reconnect().then((connected) => {
      if (connected) return;
      toast.warning(t("connection.notFoundTitle"), {
        id: "reconnect",
        description: t("connection.notFoundDescription"),
      });
    });
  };
  const readOnly = activity.status !== "online";
  const selectedLevel = viewModel.selectedLevel;
  const metadata = selectedLevel ? viewModel.metadataFor(selectedLevel) : null;
  const youTube = useYouTube(!readOnly);
  const uploader = useYouTubeUploader({
    youTube,
    online: !readOnly,
    runs: viewModel.levelData.runs,
    metadata,
    timeZone: viewModel.timeZone,
    makeVideo: (run, done) => render.open(run, undefined, done),
  });
  const canUpload = youTube.link?.available === true;

  return (
    <TooltipProvider>
      <div
        data-tufreplay-environment={TUFREPLAY_WEB_BUILD.environment}
        data-tufreplay-build-flavor={TUFREPLAY_WEB_BUILD.flavor}
        data-tufreplay-build-origin={TUFREPLAY_WEB_BUILD.expectedOrigin}
        data-tufreplay-build-sha={TUFREPLAY_WEB_BUILD.buildSha ?? undefined}
        className="flex h-dvh overflow-hidden bg-background text-foreground"
      >
        <AppSidebar
          status={activity.status}
          mockEnabled={activity.mockEnabled}
          days={viewModel.days}
          selectedDate={viewModel.selectedDay?.date ?? null}
          selectedLevelGroupId={selectedLevel?.levelGroupId ?? null}
          todayDate={viewModel.todayDate}
          timeZone={viewModel.timeZone}
          downloadCenter={downloadCenter}
          youTube={youTube}
          newUploadFailure={uploader.newFailure}
          onShowUpload={(opener) => {
            drawer.setOpen(false);
            uploader.openUpload(opener);
          }}
          mobileOpen={drawer.open}
          onMobileOpenChange={drawer.setOpen}
          reconnecting={activity.reconnecting}
          onRetry={reconnect}
          onSelectLevel={actions.selectLevel}
          onDeleteDay={actions.deleteDay}
        />
        <main className="flex min-w-0 flex-1 flex-col">
          {activity.status !== "incompatible" && viewModel.days.length > 0 ? (
            <OfflineBanner
              status={activity.status}
              reconnecting={activity.reconnecting}
              onRetry={reconnect}
            />
          ) : null}
          <AutoSubmissionBuildNotice health={activity.health} />
          {activity.status === "incompatible" || (!selectedLevel && readOnly) ? (
            <MainAreaState onOpenSidebar={drawer.show}>
              <ConnectionStatePanel
                status={activity.status}
                error={activity.error}
                versionMismatch={activity.versionMismatch}
                reconnecting={activity.reconnecting}
                onRetry={reconnect}
              />
            </MainAreaState>
          ) : !selectedLevel || !metadata ? (
            <MainAreaState onOpenSidebar={drawer.show}>
              {viewModel.selectedDay &&
              !viewModel.selectedDay.hasOpenableLevels &&
              viewModel.levelSessions.length > 0 ? (
                <ActivityEmptyState
                  title={viewModel.copy.unavailableTitle}
                  body={viewModel.copy.unavailableBody}
                />
              ) : (
                <ActivityEmptyState title={viewModel.copy.empty} body={viewModel.copy.emptyBody} />
              )}
            </MainAreaState>
          ) : (
            <ActivityWorkspace
              level={selectedLevel}
              metadata={metadata}
              summary={viewModel.levelSummary}
              chart={viewModel.levelData.chart}
              runs={viewModel.levelData.runs}
              markers={viewModel.markers}
              selectedMarker={viewModel.selectedMarker}
              selectedRun={viewModel.selectedRun}
              loading={viewModel.levelData.loading}
              error={viewModel.levelData.error}
              chartError={viewModel.levelData.chartError}
              readOnly={readOnly}
              timeZone={viewModel.timeZone}
              replayStatus={replay.status}
              replayPendingRunId={replay.pendingRunId}
              replayError={replay.error}
              replayErrorRunId={replay.errorRunId}
              recordingActions={viewModel.recordingActions}
              upload={youTube.upload}
              onRetry={viewModel.levelData.retry}
              onOpenSidebar={drawer.show}
              onSelectMarker={actions.selectMarker}
              onToggleRun={actions.toggleRun}
              onFocusRun={actions.focusRun}
              onPlayReplay={actions.openReplayChoice}
              onRender={render.open}
              onUpload={canUpload ? uploader.openRun : undefined}
              onShowUpload={uploader.openUpload}
              onCopyVideoLink={uploader.copyLink}
              onDeleteRun={actions.deleteRun}
              onSetRunLocked={actions.setRunLocked}
            />
          )}
        </main>
      </div>
      <ReplayLevelChoiceDialog
        run={viewModel.replayChoiceRun}
        pickerResult={replay.pickerResult}
        pickingRunId={replay.pickingRunId}
        replayStatus={replay.status}
        playError={replay.error}
        playErrorRunId={replay.errorRunId}
        onClose={actions.closeReplayChoice}
        onPlay={replay.play}
        onChooseAnother={replay.pickLevelFile}
        onResetPicker={replay.clearLevelFilePicker}
      />
      <ReplayLevelChoiceDialog
        purpose="render"
        run={render.levelChoiceRun}
        pickerResult={replay.pickerResult}
        pickingRunId={replay.pickingRunId}
        replayStatus={replay.status}
        playError=""
        playErrorRunId={null}
        onClose={render.closeLevelChoice}
        onPlay={render.chooseLevel}
        onChooseAnother={(runId) => replay.pickLevelFile(runId, "render")}
        onResetPicker={replay.clearLevelFilePicker}
      />
      <LegacyReplayNoticeDialog
        open={legacyReplayNotice.open}
        onConfirm={legacyReplayNotice.confirm}
      />
      <RenderDialog
        control={render.control}
        metadata={metadata ?? undefined}
        handsBack={render.handsBack}
        onUpload={canUpload ? (run) => uploader.openRun(run, true) : undefined}
      />
      <UploadDialog uploader={uploader} youTube={youTube} online={!readOnly} />
      <DownloadDialog center={downloadCenter} />
      <Toaster position="bottom-center" />
    </TooltipProvider>
  );
}
