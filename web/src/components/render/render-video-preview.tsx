import {
  FullScreenIcon,
  MinimizeScreenIcon,
  PauseIcon,
  PlayIcon,
} from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import { type ReactNode, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { RenderNotice } from "@/components/render/render-notice";
import { formatFileSize } from "@/models/activity/file-size";
import {
  openForPreview,
  type PreviewSkip,
  previewSkipReason,
} from "@/models/render/render-preview";
import type { TransferredFile } from "@/ports/received-file";
import { cn } from "@/shared/lib/cn";
import { Button } from "@/shared/ui/button";
import { Slider } from "@/shared/ui/slider";

/** Lower than its width asks for in a short window, so what is below the video stays in view. */
const picture = "aspect-video w-full max-h-[max(10rem,calc(92dvh-18.5rem))]";

/**
 * The finished video, played here with the app's own controls so it looks the
 * same in every browser. The file stays on the computer running ADOFAI: the
 * player streams only the parts it shows, so a long 4K video costs no memory.
 * A format this browser cannot play is never loaded at all.
 */
export function RenderVideoPreview({
  id,
  readVideo,
  framed = false,
}: {
  /** The render job, or the run when its last video is shown. */
  id: string;
  readVideo: (id: string) => Promise<TransferredFile>;
  /** Keeps the picture's place when the video cannot be shown here. */
  framed?: boolean;
}) {
  const { t, i18n } = useTranslation("render");
  const [url, setUrl] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [failed, setFailed] = useState(false);
  const [skip, setSkip] = useState<{ reason: PreviewSkip; size: number } | null>(null);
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
    setLoading(true);
    setFailed(false);
    setSkip(null);
    setUrl(null);
    void (async () => {
      try {
        const file = await readVideo(id);
        if (abort.signal.aborted) return;
        if (!Number.isSafeInteger(file.size) || file.size < 0)
          throw new Error("Invalid video size.");
        // The game sends nothing until the file is opened or read, so skipping costs nothing.
        if (previewSkipReason(file, canPlayVideo, true) === "format") {
          setSkip({ reason: "format", size: file.size });
          return;
        }
        const opened = await openForPreview(file, abort.signal);
        if (abort.signal.aborted) {
          void opened?.close();
          return;
        }
        if (opened) {
          releaseOnce(() => void opened.close());
          setUrl(opened.url);
          return;
        }
        // An older game cannot stream, so a small enough video is copied instead.
        const reason = previewSkipReason(file, canPlayVideo);
        if (reason) {
          setSkip({ reason, size: file.size });
          return;
        }
        const blob = await new Response(file.stream({ signal: abort.signal }), {
          headers: { "Content-Type": file.type || "application/octet-stream" },
        }).blob();
        if (abort.signal.aborted) return;
        if (blob.size !== file.size) throw new Error("Incomplete video transfer.");
        const objectUrl = URL.createObjectURL(blob);
        releaseOnce(() => URL.revokeObjectURL(objectUrl));
        setUrl(objectUrl);
      } catch {
        if (!abort.signal.aborted) setFailed(true);
      } finally {
        if (!abort.signal.aborted) setLoading(false);
      }
    })();
    return () => {
      abort.abort();
      release.current?.();
    };
  }, [id, readVideo, attempt]);

  const skipTitle = skip
    ? skip.reason === "size"
      ? t("result.previewTooLarge", { size: formatFileSize(skip.size, i18n.language) })
      : t("result.previewFormat")
    : null;
  if (skipTitle && !framed)
    return <RenderNotice title={skipTitle} message={t("result.previewElsewhere")} />;

  return (
    <div className="overflow-hidden rounded-xl border border-border bg-black text-white">
      {skipTitle ? (
        <VideoFrame>
          <p className="max-w-xs text-sm leading-relaxed text-white/80">{skipTitle}</p>
        </VideoFrame>
      ) : url && !failed ? (
        <Player
          url={url}
          onError={() => setFailed(true)}
          // The browser opened the file but cannot decode its picture, such as ProRes in Chrome.
          onNoPicture={() => {
            release.current?.();
            setUrl(null);
            setSkip({ reason: "format", size: 0 });
          }}
        />
      ) : loading ? (
        <VideoFrame>
          <p className="text-sm text-white/70">{t("result.previewLoading")}</p>
        </VideoFrame>
      ) : (
        <VideoFrame>
          <p className="max-w-xs text-sm leading-relaxed text-white/80">
            {t(framed ? "result.previewUnavailable" : "result.previewFailed")}
          </p>
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="border-white/20 bg-transparent text-white hover:bg-white/10 hover:text-white"
            onClick={() => setAttempt((value) => value + 1)}
          >
            {t("result.reload")}
          </Button>
        </VideoFrame>
      )}
    </div>
  );
}

/** As tall as the player with its controls, so nothing below moves when the video arrives. */
function VideoFrame({ children }: { children: ReactNode }) {
  return (
    <div role="status" className="pb-12">
      <div
        className={cn("flex flex-col items-center justify-center gap-3 px-6 text-center", picture)}
      >
        {children}
      </div>
    </div>
  );
}

function canPlayVideo(type: string) {
  return document.createElement("video").canPlayType(type) !== "";
}

function Player({
  url,
  onError,
  onNoPicture,
}: {
  url: string;
  onError: () => void;
  onNoPicture: () => void;
}) {
  const { t } = useTranslation("render");
  const frame = useRef<HTMLDivElement>(null);
  const video = useRef<HTMLVideoElement>(null);
  const [playing, setPlaying] = useState(false);
  const [time, setTime] = useState(0);
  const [duration, setDuration] = useState(0);
  const [fullscreen, setFullscreen] = useState(false);
  // Browsers without element full screen, such as Safari on iPhone, get no button.
  const canFullscreen = typeof document !== "undefined" && document.fullscreenEnabled;

  // Esc and the browser's own controls can leave full screen too, so follow the document.
  useEffect(() => {
    const follow = () => setFullscreen(document.fullscreenElement === frame.current);
    document.addEventListener("fullscreenchange", follow);
    return () => document.removeEventListener("fullscreenchange", follow);
  }, []);

  // The bar follows the picture every frame while it plays, not four times a second.
  useEffect(() => {
    if (!playing) return;
    let frame = requestAnimationFrame(function follow() {
      if (video.current) setTime(video.current.currentTime);
      frame = requestAnimationFrame(follow);
    });
    return () => cancelAnimationFrame(frame);
  }, [playing]);

  const toggle = () => {
    const element = video.current;
    if (!element) return;
    if (element.paused || element.ended) void element.play().catch(onError);
    else element.pause();
  };

  // The whole player goes full screen, so its own controls stay under the picture.
  const toggleFullscreen = () => {
    if (document.fullscreenElement) void document.exitFullscreen().catch(() => {});
    else void frame.current?.requestFullscreen().catch(() => {});
  };

  return (
    <div ref={frame} className={cn(fullscreen && "flex h-full flex-col bg-black")}>
      <div className={cn("relative", fullscreen && "min-h-0 flex-1")}>
        {/* biome-ignore lint/a11y/useMediaCaption: Rendered gameplay videos have no caption tracks. */}
        <video
          ref={video}
          src={url}
          playsInline
          preload="auto"
          className={cn(
            "cursor-pointer bg-black",
            fullscreen ? "size-full object-contain" : picture,
          )}
          onClick={toggle}
          onDoubleClick={canFullscreen ? toggleFullscreen : undefined}
          onPlay={() => setPlaying(true)}
          onPause={() => setPlaying(false)}
          onEnded={() => setPlaying(false)}
          onLoadedMetadata={(event) => {
            if (event.currentTarget.videoWidth === 0) onNoPicture();
          }}
          // Some files report an endless duration until they have loaded.
          onDurationChange={(event) => {
            const length = event.currentTarget.duration;
            setDuration(Number.isFinite(length) ? length : 0);
          }}
          onTimeUpdate={(event) => {
            if (!playing) setTime(event.currentTarget.currentTime);
          }}
          onError={onError}
        />
        {playing ? null : (
          <button
            type="button"
            aria-label={t("result.play")}
            onClick={toggle}
            className="absolute inset-0 m-auto flex size-14 items-center justify-center rounded-full bg-black/55 text-white backdrop-blur-md transition-transform outline-none hover:bg-black/65 focus-visible:ring-3 focus-visible:ring-white/50 active:scale-95"
          >
            <HugeiconsIcon
              aria-hidden="true"
              icon={PlayIcon}
              size={24}
              className="translate-x-0.5"
            />
          </button>
        )}
      </div>
      <div className="flex items-center gap-3 px-3 py-2">
        <Button
          type="button"
          variant="ghost"
          size="icon"
          aria-label={t(playing ? "result.pause" : "result.play")}
          className="size-8 shrink-0 rounded-full text-white hover:bg-white/10 hover:text-white"
          onClick={toggle}
        >
          <HugeiconsIcon aria-hidden="true" icon={playing ? PauseIcon : PlayIcon} size={16} />
        </Button>
        <Slider
          aria-label={t("result.seek")}
          aria-valuetext={`${clock(time)} / ${clock(duration)}`}
          min={0}
          max={duration || 1}
          step={0.01}
          value={[Math.min(time, duration || 1)]}
          disabled={!duration}
          className="flex-1"
          onValueChange={([next]) => {
            setTime(next);
            if (video.current) video.current.currentTime = next;
          }}
        />
        <span className="shrink-0 text-xs tabular-nums text-white/70">
          {clock(time)} / {clock(duration)}
        </span>
        {canFullscreen ? (
          <Button
            type="button"
            variant="ghost"
            size="icon"
            aria-label={t(fullscreen ? "result.exitFullscreen" : "result.fullscreen")}
            className="size-8 shrink-0 rounded-full text-white hover:bg-white/10 hover:text-white"
            onClick={toggleFullscreen}
          >
            <HugeiconsIcon
              aria-hidden="true"
              icon={fullscreen ? MinimizeScreenIcon : FullScreenIcon}
              size={16}
            />
          </Button>
        ) : null}
      </div>
    </div>
  );
}

function clock(seconds: number) {
  const whole = Number.isFinite(seconds) ? Math.max(0, Math.floor(seconds)) : 0;
  return `${Math.floor(whole / 60)}:${String(whole % 60).padStart(2, "0")}`;
}
