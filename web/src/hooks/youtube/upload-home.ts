/** Marks what keeps showing the upload while its window is closed: the YouTube setting, then the run. */
export const uploadHomeAttribute = "data-upload-home";

export interface FoldOffset {
  x: number;
  y: number;
}

/**
 * How far the middle of the window is from where the upload lives on, so the upload window can fold
 * into it. Null when that is off screen or motion is unwelcome.
 */
export function uploadHomeOffset(): FoldOffset | null {
  if (window.matchMedia("(prefers-reduced-motion: reduce)").matches) return null;
  for (const element of document.querySelectorAll(`[${uploadHomeAttribute}]`)) {
    const { left, top, width, height } = element.getBoundingClientRect();
    if (width === 0 || left < 0 || top < 0) continue;
    if (left > window.innerWidth || top + height > window.innerHeight) continue;
    return {
      x: left + Math.min(width, 40) / 2 - window.innerWidth / 2,
      y: top + height / 2 - window.innerHeight / 2,
    };
  }
  return null;
}
