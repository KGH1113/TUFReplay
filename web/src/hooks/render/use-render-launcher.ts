import { useLayoutEffect, useRef, useState } from "react";
import type { DownloadCenterControl } from "@/hooks/downloads/use-download-center";
import { useRenderControl } from "@/hooks/render/use-render-control";
import { useStableCallback } from "@/hooks/shared/use-stable-callback";
import type { ActivityRun } from "@/models/activity/activity-model";
import { orbitRenderNeedsRequest, orbitRenderReady } from "@/models/downloads/orbit-render-setup";

/**
 * Make a video: asks which level file to render, like a replay does, then opens the render
 * settings when OrbitRender can render, and the OrbitRender setup from the download center
 * when it cannot, so the next step is always one click away. A caller that needs the video for
 * its own next step passes `done`, and gets the screen back when the video is made or given up.
 */
export function useRenderLauncher(downloadCenter: DownloadCenterControl) {
  const done = useRef<((made: boolean) => void) | null>(null);
  const [handsBack, setHandsBack] = useState(false);
  const handBack = useStableCallback((made: boolean) => {
    const callback = done.current;
    done.current = null;
    callback?.(made);
  });
  const showSetup = useStableCallback((opener: HTMLElement | null) => {
    // Setting up OrbitRender ends with a restart, so there is nothing to come back to.
    done.current = null;
    const status = downloadCenter.state?.Renderer.Status;
    downloadCenter.showDetails("renderer", Boolean(status && orbitRenderNeedsRequest(status)), {
      reason: "render",
      focus: opener,
    });
  });
  const control = useRenderControl({ onRendererMissing: showSetup });
  const [levelChoiceRun, setLevelChoiceRun] = useState<ActivityRun | null>(null);
  // The element that asked for the video; the render settings return focus to it.
  const opener = useRef<HTMLElement | null>(null);
  const levelChosen = useRef(false);

  const open = useStableCallback(
    (run: ActivityRun, trigger?: HTMLElement, onDone?: typeof handBack) => {
      done.current = onDone ?? null;
      setHandsBack(Boolean(onDone));
      levelChosen.current = false;
      const renderer = downloadCenter.state?.Renderer;
      // While the installer is still checking, the render dialog asks the game and hands off.
      if (renderer && renderer.Status !== "checking" && !orbitRenderReady(renderer)) {
        showSetup(trigger ?? null);
        return;
      }
      opener.current =
        trigger ?? (document.activeElement instanceof HTMLElement ? document.activeElement : null);
      setLevelChoiceRun(run);
    },
  );

  /** Opens the render settings for the chosen file; no path renders the recorded level. */
  const chooseLevel = useStableCallback(async (runId: string, levelPath?: string) => {
    if (!levelChoiceRun || levelChoiceRun.id !== runId || control.busy) return false;
    levelChosen.current = true;
    control.open(levelChoiceRun, opener.current ?? undefined, levelPath);
    return true;
  });

  const closeLevelChoice = useStableCallback(() => {
    setLevelChoiceRun(null);
    if (!levelChosen.current) handBack(false);
  });

  const close = useStableCallback(() => {
    if (control.busy) return;
    control.close();
    handBack(control.phase === "completed");
  });
  useLayoutEffect(() => {
    if (control.phase === "completed" && done.current) close();
  }, [control.phase, close]);

  return {
    control: { ...control, close },
    /** The finished video goes back to the caller, so its own screen is left out. */
    handsBack,
    open,
    levelChoiceRun,
    chooseLevel,
    closeLevelChoice,
  };
}
