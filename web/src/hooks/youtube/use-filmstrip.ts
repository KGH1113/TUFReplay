import { useEffect, useRef, useState } from "react";

/** Enough for a few looks at different places, and about 25 MB. */
const maximumPictures = 320;

/**
 * Small pictures from all over a video for its timeline, by the moment they show. A second, hidden
 * player collects the ones asked for, one after the other, and stands back while the person is busy
 * with the large one.
 */
export function useFilmstrip({
  url,
  moments,
  width,
  height,
  held,
}: {
  url: string | null;
  /** In the order they are needed. */
  moments: readonly number[];
  /** The size of one picture in real pixels. */
  width: number;
  height: number;
  held: boolean;
}) {
  const strip = useRef<Filmstrip | null>(null);
  const [pictures, setPictures] = useState<ReadonlyMap<number, HTMLCanvasElement>>(new Map());

  useEffect(() => {
    if (!url) return;
    setPictures(new Map());
    const current = new Filmstrip(url, width, height, setPictures);
    strip.current = current;
    return () => {
      strip.current = null;
      current.close();
    };
  }, [url, width, height]);

  // After the strip exists, which the effect above makes sure of.
  useEffect(() => {
    if (url) strip.current?.show(moments, held);
  }, [url, moments, held]);

  return pictures;
}

class Filmstrip {
  private readonly video = document.createElement("video");
  private readonly ready: Promise<void>;
  private pictures = new Map<number, HTMLCanvasElement>();
  private moments: readonly number[] = [];
  private held = false;
  private working = false;
  private closed = false;
  private answer: { resolve: () => void; reject: (error: Error) => void } | null = null;

  constructor(
    url: string,
    private readonly width: number,
    private readonly height: number,
    private readonly changed: (pictures: ReadonlyMap<number, HTMLCanvasElement>) => void,
  ) {
    this.video.muted = true;
    this.video.playsInline = true;
    this.video.preload = "auto";
    // Without this the page may show the pictures but not read them.
    this.video.crossOrigin = "anonymous";
    this.video.addEventListener("loadeddata", () => this.answer?.resolve());
    this.video.addEventListener("seeked", () => this.answer?.resolve());
    this.video.addEventListener("error", () => this.answer?.reject(new Error("No pictures.")));
    this.ready = this.nextAnswer();
    this.video.src = url;
  }

  show(moments: readonly number[], held: boolean) {
    this.moments = moments;
    this.held = held;
    if (!this.working) void this.work();
  }

  close() {
    this.closed = true;
    this.answer?.reject(new Error("Closed."));
    this.video.removeAttribute("src");
    this.video.load();
  }

  private async work() {
    this.working = true;
    try {
      await this.ready;
      while (!this.held && !this.closed) {
        const next = this.moments.find((moment) => !this.pictures.has(moment));
        if (next === undefined) break;
        const arrived = this.nextAnswer();
        this.video.currentTime = next;
        await arrived;
        this.keep(next);
      }
    } catch {
      // The timeline works without its pictures.
    } finally {
      this.working = false;
    }
  }

  private keep(moment: number) {
    const picture = document.createElement("canvas");
    picture.width = this.width;
    picture.height = this.height;
    picture
      .getContext("2d", { alpha: false })
      ?.drawImage(this.video, 0, 0, this.width, this.height);
    // A new map tells React, and dropping the oldest keeps the memory in bounds.
    const kept = [...this.pictures].slice(1 - maximumPictures);
    this.pictures = new Map([...kept, [moment, picture]]);
    this.changed(this.pictures);
  }

  private nextAnswer() {
    return new Promise<void>((resolve, reject) => {
      this.answer = { resolve, reject };
    });
  }
}
