import {
  type Framing,
  type PictureSize,
  type Thumbnail,
  type ThumbnailSource,
  thumbnailCrop,
  thumbnailMaximumBytes,
  thumbnailSizes,
} from "@/models/youtube/thumbnail";

/** Opens an image file as this browser shows it, the right way up. Rejects anything else. */
export async function openPicture(file: Blob) {
  const url = URL.createObjectURL(file);
  try {
    const picture = new Image();
    picture.src = url;
    await picture.decode();
    const size = { width: picture.naturalWidth, height: picture.naturalHeight };
    if (size.width === 0 || size.height === 0) throw new Error("The image has no size of its own.");
    return { picture, size };
  } finally {
    // The decoded picture stays with its element.
    URL.revokeObjectURL(url);
  }
}

/** Makes what YouTube gets from a frame or an image: the best JPEG that is not too large. */
export async function makeThumbnail(
  picture: CanvasImageSource,
  size: PictureSize,
  framing: Framing,
  source: ThumbnailSource,
): Promise<Thumbnail> {
  const crop = thumbnailCrop(size, framing);
  const canvas = document.createElement("canvas");
  const context = canvas.getContext("2d", { alpha: false });
  if (!context) throw new Error("No canvas in this browser.");
  for (const { width, height } of thumbnailSizes(crop.width)) {
    canvas.width = width;
    canvas.height = height;
    context.imageSmoothingQuality = "high";
    context.drawImage(picture, crop.x, crop.y, crop.width, crop.height, 0, 0, width, height);
    for (const quality of [0.92, 0.84, 0.76]) {
      const image = await toJpeg(canvas, quality);
      if (image.size > thumbnailMaximumBytes) continue;
      const url = URL.createObjectURL(image);
      // Ready to show, so that it never appears a moment later than the rest.
      const shown = new Image();
      shown.src = url;
      await shown.decode();
      return { image, url, source };
    }
  }
  throw new Error("The picture is too detailed for a thumbnail.");
}

function toJpeg(canvas: HTMLCanvasElement, quality: number) {
  return new Promise<Blob>((resolve, reject) =>
    canvas.toBlob(
      (blob) => (blob ? resolve(blob) : reject(new Error("The picture could not be saved."))),
      "image/jpeg",
      quality,
    ),
  );
}
