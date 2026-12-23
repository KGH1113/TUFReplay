import { useCallback, useEffect, useRef, useState } from "react";
import type { Thumbnail } from "@/models/youtube/thumbnail";

/**
 * The thumbnail chosen for each run, and the one that went out with the last upload. They live as
 * long as the page: text comes back after a reload, but a picture is too large for the browser's
 * small storage.
 */
export function useThumbnails() {
  const [chosen, setChosen] = useState<ReadonlyMap<string, Thumbnail | null>>(new Map());
  const [sent, setSent] = useState<{ uploadId: string; thumbnail: Thumbnail | null } | null>(null);

  // A picture is let go once neither a run nor the upload shows it.
  const kept = useRef<ReadonlySet<Thumbnail>>(new Set());
  useEffect(() => {
    const shown = new Set([...chosen.values(), sent?.thumbnail].filter((one) => one != null));
    for (const thumbnail of kept.current)
      if (!shown.has(thumbnail)) URL.revokeObjectURL(thumbnail.url);
    kept.current = shown;
  }, [chosen, sent]);

  return {
    /** Null when it was removed, and undefined when nothing was ever chosen. */
    chosenFor: (runId: string) => chosen.get(runId),
    sentWith: (uploadId: string) => (sent?.uploadId === uploadId ? sent.thumbnail : undefined),
    choose: useCallback((runId: string, thumbnail: Thumbnail | null | undefined) => {
      setChosen((current) => {
        const next = new Map(current);
        if (thumbnail === undefined) next.delete(runId);
        else next.set(runId, thumbnail);
        return next;
      });
    }, []),
    send: useCallback(
      (uploadId: string, thumbnail: Thumbnail | null) => setSent({ uploadId, thumbnail }),
      [],
    ),
  };
}
