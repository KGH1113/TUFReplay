import { useEffect, useRef, useState } from "react";
import { useStableCallback } from "@/hooks/shared/use-stable-callback";
import { makeThumbnail, openPicture } from "@/hooks/youtube/thumbnail-picture";
import {
  centeredFraming,
  type Framing,
  fitsThumbnail,
  type PictureSize,
  type Thumbnail,
} from "@/models/youtube/thumbnail";

/** An image that is being fitted, and where its thumbnail starts out. */
export interface FramedImage {
  name: string;
  file: Blob;
  picture: HTMLImageElement;
  size: PictureSize;
  framing: Framing;
}

type Editing = { kind: "moment"; seconds: number } | { kind: "image"; image: FramedImage };

/**
 * Making a thumbnail: which editor lies over the window, and images that need none because they
 * already have the right shape.
 */
export function useThumbnailEditing({
  active,
  thumbnail,
  onChange,
}: {
  /** False once the window closes or the upload has left with its thumbnail. */
  active: boolean;
  thumbnail: Thumbnail | null;
  onChange: (thumbnail: Thumbnail | null) => void;
}) {
  const [editing, setEditing] = useState<Editing | null>(null);
  /** The last file was no image this browser knows. */
  const [unreadable, setUnreadable] = useState(false);
  /** Where the new thumbnail was on screen, to bring it to its place from there. */
  const [arrival, setArrival] = useState<DOMRect | null>(null);
  const opener = useRef<HTMLElement | null>(null);

  useEffect(() => {
    if (active) return;
    setEditing(null);
    setUnreadable(false);
    setArrival(null);
  }, [active]);

  const edit = (next: Editing) => {
    if (!editing && document.activeElement instanceof HTMLElement)
      opener.current = document.activeElement;
    setUnreadable(false);
    setEditing(next);
  };

  const close = useStableCallback(() => {
    setEditing(null);
    const target = opener.current;
    opener.current = null;
    // What lies under the editor can take focus again once it is gone.
    requestAnimationFrame(() => target?.isConnected && target.focus({ preventScroll: true }));
  });

  const finish = useStableCallback((next: Thumbnail, from: DOMRect | null) => {
    setArrival(from);
    onChange(next);
    close();
  });

  const openImage = async (file: Blob, name: string, framing: Framing | null) => {
    try {
      const { picture, size } = await openPicture(file);
      if (framing || !fitsThumbnail(size)) {
        const start = framing ?? centeredFraming;
        edit({ kind: "image", image: { name, file, picture, size, framing: start } });
        return;
      }
      // Nothing to decide: it goes out as it is.
      const source = { kind: "image", name, file, framing: centeredFraming } as const;
      finish(await makeThumbnail(picture, size, centeredFraming, source), null);
      setUnreadable(false);
    } catch {
      setUnreadable(true);
    }
  };

  return {
    editing,
    unreadable,
    arrival,
    close,
    finish,
    pickMoment: useStableCallback((seconds: number) => {
      const source = thumbnail?.source;
      edit({ kind: "moment", seconds: source?.kind === "moment" ? source.seconds : seconds });
    }),
    takeImage: useStableCallback((file: File) => void openImage(file, file.name, null)),
    /** Back to where the current thumbnail was made. */
    adjust: useStableCallback(() => {
      const source = thumbnail?.source;
      if (source?.kind === "moment") edit({ kind: "moment", seconds: source.seconds });
      else if (source) void openImage(source.file, source.name, source.framing);
    }),
    remove: useStableCallback(() => {
      setArrival(null);
      onChange(null);
    }),
  };
}
