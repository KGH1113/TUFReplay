/** YouTube shows thumbnails at this shape and adds bars to any other. */
export const thumbnailAspect = 16 / 9;

/** The largest picture that is sent. YouTube takes this much for every kind of video. */
export const thumbnailMaximumBytes = 2_000_000;

/** YouTube asks for at least this width. A smaller picture is enlarged and looks soft. */
export const thumbnailMinimumWidth = 640;

/** The closest an image can be moved in. */
export const maximumImageZoom = 4;

export interface PictureSize {
  width: number;
  height: number;
}

/** Which part of a picture fills the thumbnail. */
export interface Framing {
  /** 1 shows as much as fits, and 2 half of that. */
  zoom: number;
  /** The middle of the thumbnail in the picture, from 0 to 1. */
  x: number;
  y: number;
}

export const centeredFraming: Framing = { zoom: 1, x: 0.5, y: 0.5 };

/** Where a thumbnail comes from, to come back to it and change it. */
export type ThumbnailSource =
  | { kind: "moment"; seconds: number }
  | { kind: "image"; name: string; file: Blob; framing: Framing };

export interface Thumbnail {
  /** Exactly what YouTube gets, and where the page finds it. */
  image: Blob;
  url: string;
  source: ThumbnailSource;
}

/** The part of a picture that fills the thumbnail, in the picture's own pixels. */
export function thumbnailCrop(size: PictureSize, framing: Framing) {
  const width = Math.min(size.width, size.height * thumbnailAspect) / framing.zoom;
  const height = width / thumbnailAspect;
  return {
    x: framing.x * size.width - width / 2,
    y: framing.y * size.height - height / 2,
    width,
    height,
  };
}

/** The same framing, moved and zoomed back until the picture covers the whole thumbnail. */
export function settleFraming(size: PictureSize, framing: Framing): Framing {
  const zoom = clamp(framing.zoom, 1, maximumImageZoom);
  const crop = thumbnailCrop(size, { ...framing, zoom });
  const marginX = crop.width / size.width / 2;
  const marginY = crop.height / size.height / 2;
  return {
    zoom,
    x: clamp(framing.x, marginX, 1 - marginX),
    y: clamp(framing.y, marginY, 1 - marginY),
  };
}

/** Zooms with one point of the thumbnail (0 to 1 from its top left) staying where it is. */
export function zoomFraming(
  size: PictureSize,
  framing: Framing,
  zoom: number,
  point = { x: 0.5, y: 0.5 },
): Framing {
  const before = thumbnailCrop(size, framing);
  const next = clamp(zoom, 1, maximumImageZoom);
  const after = thumbnailCrop(size, { ...framing, zoom: next });
  return settleFraming(size, {
    zoom: next,
    x: framing.x + ((point.x - 0.5) * (before.width - after.width)) / size.width,
    y: framing.y + ((point.y - 0.5) * (before.height - after.height)) / size.height,
  });
}

/** True when a picture can be used as it is: nothing is cut off and it is large enough. */
export function fitsThumbnail({ width, height }: PictureSize) {
  const shape = width / height / thumbnailAspect;
  return shape > 0.99 && shape < 1.01 && width >= thumbnailMinimumWidth;
}

/**
 * The sizes to try for a thumbnail, best first: never more pixels than the picture has, but always
 * the size YouTube has shown everywhere.
 */
export function thumbnailSizes(cropWidth: number): PictureSize[] {
  return [3840, 2560, 1920, 1280]
    .filter((width) => width <= Math.max(1280, cropWidth * 1.01))
    .map((width) => ({ width, height: width / thumbnailAspect }));
}

/** Why the video has no thumbnail, and whether the channel has to be verified first. */
export type ThumbnailProblem = "verify" | "limit" | "quota" | "image" | "failed";

const problems: Record<string, ThumbnailProblem> = {
  // YouTube answers "forbidden" to channels that have not confirmed a phone number.
  youtube_forbidden: "verify",
  youtube_upload_limit_reached: "limit",
  youtube_quota_exceeded: "quota",
  youtube_thumbnail_invalid: "image",
};

export function thumbnailProblem(code: string | null): ThumbnailProblem {
  return problems[code ?? ""] ?? "failed";
}

function clamp(value: number, minimum: number, maximum: number) {
  return Math.min(Math.max(value, minimum), Math.max(minimum, maximum));
}
