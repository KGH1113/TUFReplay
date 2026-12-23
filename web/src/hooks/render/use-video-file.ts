import { useCallback, useEffect, useRef, useState } from "react";
import {
  openForPreview,
  type PreviewSkip,
  previewSkipReason,
} from "@/models/render/render-preview";
import type { TransferredFile } from "@/ports/received-file";

/** Skipped means that this browser could not show the video, so it was not loaded. */
export type VideoFileState =
  | { status: "loading" }
  | { status: "ready"; url: string }
  | { status: "skipped"; reason: PreviewSkip; size: number }
  | { status: "failed" };

/**
 * A finished video for a player in the page. The file stays on the computer running ADOFAI and is
 * streamed as it is shown; it is closed there when the player goes away.
 */
export function useVideoFile(id: string, readVideo: (id: string) => Promise<TransferredFile>) {
  const [state, setState] = useState<VideoFileState>({ status: "loading" });
  const [attempt, setAttempt] = useState(0);
  // Closes the streamed file in the game, or frees the copied one.
  const release = useRef<(() => void) | null>(null);

  // biome-ignore lint/correctness/useExhaustiveDependencies: A retry starts a fresh transfer.
  useEffect(() => {
    const abort = new AbortController();
    const releaseOnce = (free: () => void) => {
      release.current = () => {
        release.current = null;
        free();
      };
    };
    setState({ status: "loading" });
    void (async () => {
      try {
        const file = await readVideo(id);
        if (abort.signal.aborted) return;
        if (!Number.isSafeInteger(file.size) || file.size < 0)
          throw new Error("Invalid video size.");
        // The game sends nothing until the file is opened or read, so skipping costs nothing.
        if (previewSkipReason(file, canPlayVideo, true) === "format") {
          setState({ status: "skipped", reason: "format", size: file.size });
          return;
        }
        const opened = await openForPreview(file, abort.signal);
        if (abort.signal.aborted) {
          void opened?.close();
          return;
        }
        if (opened) {
          releaseOnce(() => void opened.close());
          setState({ status: "ready", url: opened.url });
          return;
        }
        // An older game cannot stream, so a small enough video is copied instead.
        const reason = previewSkipReason(file, canPlayVideo);
        if (reason) {
          setState({ status: "skipped", reason, size: file.size });
          return;
        }
        const blob = await new Response(file.stream({ signal: abort.signal }), {
          headers: { "Content-Type": file.type || "application/octet-stream" },
        }).blob();
        if (abort.signal.aborted) return;
        if (blob.size !== file.size) throw new Error("Incomplete video transfer.");
        const url = URL.createObjectURL(blob);
        releaseOnce(() => URL.revokeObjectURL(url));
        setState({ status: "ready", url });
      } catch {
        if (!abort.signal.aborted) setState({ status: "failed" });
      }
    })();
    return () => {
      abort.abort();
      release.current?.();
    };
  }, [id, readVideo, attempt]);

  return {
    state,
    retry: useCallback(() => setAttempt((value) => value + 1), []),
    /** The player gave up on the file. */
    fail: useCallback(() => setState({ status: "failed" }), []),
    /** The browser opened the file but cannot decode its picture, such as ProRes in Chrome. */
    skip: useCallback(() => {
      release.current?.();
      setState({ status: "skipped", reason: "format", size: 0 });
    }, []),
  };
}

function canPlayVideo(type: string) {
  return document.createElement("video").canPlayType(type) !== "";
}
