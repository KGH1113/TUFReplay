import {
  NextIcon,
  PauseIcon,
  PlayIcon,
  PreviousIcon,
  SearchAddIcon,
  SearchMinusIcon,
} from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import { type ReactNode, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { EditorStage, ThumbnailEditor } from "@/components/youtube/thumbnail-editor";
import { VideoTimeline } from "@/components/youtube/video-timeline";
import { useVideoFile } from "@/hooks/render/use-video-file";
import { useStableCallback } from "@/hooks/shared/use-stable-callback";
import { makeThumbnail } from "@/hooks/youtube/thumbnail-picture";
import { useVideoMoment } from "@/hooks/youtube/use-video-moment";
import { centeredFraming, type Thumbnail } from "@/models/youtube/thumbnail";
import {
  formatMoment,
  maximumTimelineZoom,
  sliderAtZoom,
  usualFrameRate,
  zoomAtSlider,
} from "@/models/youtube/video-timeline";
import type { TransferredFile } from "@/ports/received-file";
import { Button } from "@/shared/ui/button";
import { Slider } from "@/shared/ui/slider";

/**
 * Picks one frame of the video as its thumbnail, like in a video editor: the frame above, and below
 * it the whole video as a strip to scrub, step through and look at closely.
 */
export function MomentPicker({
  runId,
  readVideo,
  frameRate,
  start,
  about,
  onDone,
  onCancel,
  onPickImage,
}: {
  runId: string;
  readVideo: (runId: string) => Promise<TransferredFile>;
  frameRate: number | null;
  /** Where to begin, in seconds. */
  start: number;
  about: ReactNode;
  /** The thumbnail, and where its frame was on screen. */
  onDone: (thumbnail: Thumbnail, from: DOMRect | null) => void;
  onCancel: () => void;
  onPickImage: () => void;
}) {
  const { t } = useTranslation("youtube");
  const { t: renderT } = useTranslation("render");
  const { state, retry, fail, skip } = useVideoFile(runId, readVideo);
  const video = useRef<HTMLVideoElement>(null);
  const moment = useVideoMoment({ video, frameRate: frameRate ?? usualFrameRate, start });
  const [zoom, setZoom] = useState(1);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const closest = maximumTimelineZoom(moment.duration);
  const ready = state.status === "ready" && moment.duration > 0;

  const use = useStableCallback(async () => {
    const element = video.current;
    if (!element || !ready || busy) return;
    setBusy(true);
    setFailed(false);
    try {
      await moment.settle();
      const thumbnail = await makeThumbnail(
        element,
        { width: element.videoWidth, height: element.videoHeight },
        centeredFraming,
        { kind: "moment", seconds: element.currentTime },
      );
      onDone(thumbnail, element.getBoundingClientRect());
    } catch {
      setFailed(true);
      setBusy(false);
    }
  });

  return (
    <ThumbnailEditor
      title={t("thumbnail.momentTitle")}
      about={about}
      confirm={t("thumbnail.useMoment")}
      busy={busy}
      disabled={!ready}
      failed={failed}
      onConfirm={() => void use()}
      onCancel={onCancel}
    >
      <EditorStage>
        {state.status === "ready" ? (
          <>
            <Glow video={video} />
            <video
              ref={video}
              src={state.url}
              // Without this the page may show the picture but not read it.
              crossOrigin="anonymous"
              playsInline
              preload="auto"
              className="absolute inset-0 m-auto aspect-video w-[min(100cqw,177.78cqh)] cursor-pointer object-cover"
              onClick={moment.toggle}
              onLoadedMetadata={(event) => {
                if (event.currentTarget.videoWidth === 0) skip();
              }}
              onError={fail}
              {...moment.events}
            />
          </>
        ) : (
          <div
            role="status"
            className="flex h-full flex-col items-center justify-center gap-3 px-6 text-center text-sm leading-relaxed text-white/80"
          >
            <p className="max-w-sm text-pretty">
              {state.status === "loading"
                ? renderT("result.previewLoading")
                : state.status === "failed"
                  ? renderT("result.previewUnavailable")
                  : t("thumbnail.cannotShow")}
            </p>
            {state.status === "loading" ? null : (
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="border-white/20 bg-transparent text-white hover:bg-white/10 hover:text-white"
                onClick={state.status === "failed" ? retry : onPickImage}
              >
                {state.status === "failed" ? renderT("result.reload") : t("thumbnail.pickImage")}
              </Button>
            )}
          </div>
        )}
      </EditorStage>
      <div className="grid h-14 shrink-0 grid-cols-[1fr_auto] items-center gap-3 sm:grid-cols-[1fr_auto_1fr]">
        <p className="truncate text-sm tabular-nums">
          <span className="font-semibold">{formatMoment(moment.seconds, true)}</span>
          <span className="text-xs text-muted-foreground"> / {formatMoment(moment.duration)}</span>
        </p>
        <div className="flex items-center gap-1">
          <StepButton
            label={t("thumbnail.back")}
            icon={PreviousIcon}
            disabled={!ready}
            onStep={() => moment.step(-1)}
          />
          <Button
            type="button"
            variant="secondary"
            size="icon"
            className="rounded-full"
            disabled={!ready}
            aria-label={renderT(moment.playing ? "result.pause" : "result.play")}
            onClick={moment.toggle}
          >
            <HugeiconsIcon
              aria-hidden="true"
              icon={moment.playing ? PauseIcon : PlayIcon}
              className={moment.playing ? "size-4" : "size-4 translate-x-px"}
            />
          </Button>
          <StepButton
            label={t("thumbnail.forward")}
            icon={NextIcon}
            disabled={!ready}
            onStep={() => moment.step(1)}
          />
        </div>
        <div className="flex min-w-0 items-center justify-end gap-1 max-sm:hidden">
          <ZoomButton
            label={t("thumbnail.zoomOut")}
            icon={SearchMinusIcon}
            disabled={!ready || zoom <= 1}
            onClick={() => setZoom(Math.max(1, zoom / 2))}
          />
          <Slider
            aria-label={t("thumbnail.zoom")}
            className="w-24 [&_[data-slot=slider-range]]:bg-foreground/60 [&_[data-slot=slider-thumb]]:border-foreground/50"
            min={0}
            max={1}
            step={0.01}
            disabled={!ready || closest <= 1}
            value={[sliderAtZoom(zoom, closest)]}
            onValueChange={([position]) => setZoom(zoomAtSlider(position, closest))}
          />
          <ZoomButton
            label={t("thumbnail.zoomIn")}
            icon={SearchAddIcon}
            disabled={!ready || zoom >= closest}
            onClick={() => setZoom(Math.min(closest, zoom * 2))}
          />
        </div>
      </div>
      <VideoTimeline
        url={state.status === "ready" ? state.url : ""}
        duration={ready ? moment.duration : 0}
        seconds={moment.seconds}
        playing={moment.playing}
        zoom={zoom}
        onZoom={setZoom}
        onSeek={moment.seek}
        onStep={moment.step}
        onToggle={moment.toggle}
        onConfirm={() => void use()}
      />
    </ThumbnailEditor>
  );
}

/** Steps once, and keeps stepping while it is held down. */
function StepButton({
  label,
  icon,
  disabled,
  onStep,
}: {
  label: string;
  icon: typeof NextIcon;
  disabled: boolean;
  onStep: () => void;
}) {
  const step = useStableCallback(onStep);
  const [pressed, setPressed] = useState(false);
  useEffect(() => {
    if (!pressed) return;
    let timer = setTimeout(function again() {
      step();
      timer = setTimeout(again, 60);
    }, 350);
    return () => clearTimeout(timer);
  }, [pressed, step]);
  const release = () => setPressed(false);
  return (
    <Button
      type="button"
      variant="ghost"
      size="icon"
      className="rounded-full"
      aria-label={label}
      disabled={disabled}
      onPointerDown={(event) => {
        if (event.button !== 0) return;
        step();
        setPressed(true);
      }}
      onPointerUp={release}
      onPointerLeave={release}
      onPointerCancel={release}
      onClick={(event) => {
        // From the keyboard, where nothing was pressed before.
        if (event.detail === 0) step();
      }}
    >
      <HugeiconsIcon aria-hidden="true" icon={icon} className="size-4" />
    </Button>
  );
}

function ZoomButton({
  label,
  icon,
  disabled,
  onClick,
}: {
  label: string;
  icon: typeof NextIcon;
  disabled: boolean;
  onClick: () => void;
}) {
  return (
    <Button
      type="button"
      variant="ghost"
      size="icon-sm"
      className="text-muted-foreground hover:text-foreground"
      aria-label={label}
      disabled={disabled}
      onClick={onClick}
    >
      <HugeiconsIcon aria-hidden="true" icon={icon} className="size-4" />
    </Button>
  );
}

/** The video's own colors, far out of focus, fill the room beside it. */
function Glow({ video }: { video: React.RefObject<HTMLVideoElement | null> }) {
  const canvas = useRef<HTMLCanvasElement>(null);
  useEffect(() => {
    const element = video.current;
    if (!element) return;
    let shown = 0;
    const draw = () => {
      // Often enough to follow the video, seldom enough to cost nothing.
      if (!element.paused && performance.now() - shown < 100) return;
      shown = performance.now();
      canvas.current?.getContext("2d", { alpha: false })?.drawImage(element, 0, 0, 32, 18);
    };
    const events = ["loadeddata", "seeked", "timeupdate"] as const;
    for (const name of events) element.addEventListener(name, draw);
    return () => {
      for (const name of events) element.removeEventListener(name, draw);
    };
  }, [video]);
  return (
    <div aria-hidden="true" className="absolute inset-0 scale-125 opacity-45 blur-2xl">
      <canvas ref={canvas} width={32} height={18} className="size-full" />
    </div>
  );
}
