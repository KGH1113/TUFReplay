import { type DragEvent, useEffect, useState } from "react";

/**
 * Takes an image dropped anywhere on a window that is open. Beside the window, a dropped file does
 * nothing, where the browser would replace the whole page with it.
 */
export function useImageDrop({
  open,
  enabled,
  onImage,
}: {
  open: boolean;
  /** False while an image could not be used. */
  enabled: boolean;
  onImage: (file: File) => void;
}) {
  const [over, setOver] = useState(false);

  useEffect(() => {
    if (!open) return;
    const ignore = (event: globalThis.DragEvent) => {
      if (event.defaultPrevented || !hasFile(event.dataTransfer)) return;
      event.preventDefault();
      if (event.dataTransfer) event.dataTransfer.dropEffect = "none";
    };
    window.addEventListener("dragover", ignore);
    window.addEventListener("drop", ignore);
    return () => {
      window.removeEventListener("dragover", ignore);
      window.removeEventListener("drop", ignore);
      setOver(false);
    };
  }, [open]);

  return {
    /** An image is held over the window. */
    dropping: enabled && over,
    dropEvents: {
      onDragOver: (event: DragEvent) => {
        if (!hasFile(event.dataTransfer)) return;
        event.preventDefault();
        event.dataTransfer.dropEffect = enabled ? "copy" : "none";
        setOver(true);
      },
      onDragLeave: (event: DragEvent) => {
        // Moving on to something inside the window is no leaving.
        const next = event.relatedTarget;
        if (!(next instanceof Node && event.currentTarget.contains(next))) setOver(false);
      },
      onDrop: (event: DragEvent) => {
        if (!hasFile(event.dataTransfer)) return;
        event.preventDefault();
        setOver(false);
        const file = event.dataTransfer.files[0];
        if (enabled && file) onImage(file);
      },
    },
  };
}

function hasFile(transfer: DataTransfer | null) {
  return transfer?.types.includes("Files") === true;
}
