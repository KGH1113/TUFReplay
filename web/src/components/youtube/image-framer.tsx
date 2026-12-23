import { Image01Icon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import {
  type KeyboardEvent,
  type PointerEvent,
  type ReactNode,
  useEffect,
  useRef,
  useState,
} from "react";
import { useTranslation } from "react-i18next";
import { EditorStage, ThumbnailEditor } from "@/components/youtube/thumbnail-editor";
import { useElementWidth } from "@/hooks/shared/use-element-width";
import { useObjectUrl } from "@/hooks/shared/use-object-url";
import { useStableCallback } from "@/hooks/shared/use-stable-callback";
import { makeThumbnail } from "@/hooks/youtube/thumbnail-picture";
import type { FramedImage } from "@/hooks/youtube/use-thumbnail-editing";
import {
  type Framing,
  maximumImageZoom,
  settleFraming,
  type Thumbnail,
  thumbnailCrop,
  thumbnailMinimumWidth,
  zoomFraming,
} from "@/models/youtube/thumbnail";
import { cn } from "@/shared/lib/cn";
import { Slider } from "@/shared/ui/slider";

/**
 * Fits an image of any shape into the thumbnail: what falls outside stays visible but dark, and the
 * image can be dragged and enlarged under the frame.
 */
export function ImageFramer({
  image,
  about,
  onDone,
  onCancel,
}: {
  image: FramedImage;
  about: ReactNode;
  onDone: (thumbnail: Thumbnail, from: DOMRect | null) => void;
  onCancel: () => void;
}) {
  const { t } = useTranslation("youtube");
  const { size, picture } = image;
  const url = useObjectUrl(image.file);
  const [framing, setFraming] = useState(() => settleFraming(size, image.framing));
  const [dragging, setDragging] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const { ref: measure, width: frameWidth } = useElementWidth<HTMLDivElement>();
  const frame = useRef<HTMLDivElement | null>(null);
  const drag = useRef<{ x: number; y: number; framing: Framing } | null>(null);

  const crop = thumbnailCrop(size, framing);
  /** Screen pixels for each pixel of the image. */
  const scale = crop.width > 0 ? frameWidth / crop.width : 0;

  const use = useStableCallback(async () => {
    if (busy) return;
    setBusy(true);
    setFailed(false);
    const settled = settleFraming(size, framing);
    try {
      const thumbnail = await makeThumbnail(picture, size, settled, {
        kind: "image",
        name: image.name,
        file: image.file,
        framing: settled,
      });
      onDone(thumbnail, frame.current?.getBoundingClientRect() ?? null);
    } catch {
      setFailed(true);
      setBusy(false);
    }
  });

  const onPointerDown = (event: PointerEvent<HTMLDivElement>) => {
    if (event.button !== 0) return;
    event.preventDefault();
    event.currentTarget.focus({ preventScroll: true });
    event.currentTarget.setPointerCapture(event.pointerId);
    drag.current = { x: event.clientX, y: event.clientY, framing };
    setDragging(true);
  };
  const onPointerMove = (event: PointerEvent<HTMLDivElement>) => {
    const from = drag.current;
    if (!from || scale === 0) return;
    const moved = {
      ...from.framing,
      x: from.framing.x - (event.clientX - from.x) / scale / size.width,
      y: from.framing.y - (event.clientY - from.y) / scale / size.height,
    };
    // Past the image's edge it follows less and less, and springs back when let go.
    const settled = settleFraming(size, moved);
    setFraming({
      ...moved,
      x: settled.x + soften((moved.x - settled.x) * size.width * scale) / scale / size.width,
      y: settled.y + soften((moved.y - settled.y) * size.height * scale) / scale / size.height,
    });
  };
  const release = () => {
    if (!drag.current) return;
    drag.current = null;
    setDragging(false);
    setFraming((current) => settleFraming(size, current));
  };

  const onWheel = useStableCallback((event: WheelEvent) => {
    event.preventDefault();
    const box = frame.current?.getBoundingClientRect();
    if (!box || drag.current) return;
    const lines = event.deltaMode === 1 ? 16 : 1;
    setFraming((current) =>
      zoomFraming(size, current, current.zoom * Math.exp(-event.deltaY * lines * 0.004), {
        x: (event.clientX - box.left) / box.width,
        y: (event.clientY - box.top) / box.height,
      }),
    );
  });
  const area = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const element = area.current;
    element?.addEventListener("wheel", onWheel, { passive: false });
    return () => element?.removeEventListener("wheel", onWheel);
  }, [onWheel]);

  const onKeyDown = (event: KeyboardEvent) => {
    const move = (x: number, y: number) =>
      setFraming((current) =>
        settleFraming(size, {
          ...current,
          x: current.x + (x * (event.shiftKey ? 0.1 : 0.02) * crop.width) / size.width,
          y: current.y + (y * (event.shiftKey ? 0.1 : 0.02) * crop.height) / size.height,
        }),
      );
    const enlarge = (factor: number) =>
      setFraming((current) => zoomFraming(size, current, current.zoom * factor));
    const actions: Record<string, () => void> = {
      ArrowLeft: () => move(-1, 0),
      ArrowRight: () => move(1, 0),
      ArrowUp: () => move(0, -1),
      ArrowDown: () => move(0, 1),
      "+": () => enlarge(1.1),
      "=": () => enlarge(1.1),
      "-": () => enlarge(1 / 1.1),
      Enter: () => void use(),
    };
    const action = actions[event.key];
    if (!action || event.altKey || event.ctrlKey || event.metaKey) return;
    event.preventDefault();
    action();
  };

  return (
    <ThumbnailEditor
      title={t("thumbnail.imageTitle")}
      about={about}
      confirm={t("thumbnail.useImage")}
      busy={busy}
      disabled={false}
      failed={failed}
      onConfirm={() => void use()}
      onCancel={onCancel}
    >
      <EditorStage>
        {/* biome-ignore lint/a11y/useSemanticElements: A frame to move has no element of its own. */}
        <div
          ref={area}
          data-editor-focus
          role="group"
          // biome-ignore lint/a11y/noNoninteractiveTabindex: Arrow keys move the image.
          tabIndex={0}
          aria-label={t("thumbnail.frame")}
          onPointerDown={onPointerDown}
          onPointerMove={onPointerMove}
          onPointerUp={release}
          onPointerCancel={release}
          onKeyDown={onKeyDown}
          className={cn(
            "absolute inset-0 touch-none overflow-hidden rounded-xl outline-none select-none focus-visible:ring-3 focus-visible:ring-ring/50 focus-visible:ring-inset",
            dragging ? "cursor-grabbing" : "cursor-grab",
          )}
        >
          <div
            ref={(element) => {
              frame.current = element;
              measure(element);
            }}
            className="absolute inset-0 m-auto aspect-video w-[min(100cqw-3rem,177.78cqh-7rem)]"
          >
            <img
              src={url ?? undefined}
              alt=""
              draggable={false}
              className={cn(
                "absolute top-0 left-0 max-w-none origin-top-left will-change-transform",
                !dragging &&
                  "transition-transform duration-200 ease-out-quint motion-reduce:transition-none",
              )}
              style={{
                width: size.width,
                height: size.height,
                transform: `translate(${-crop.x * scale}px, ${-crop.y * scale}px) scale(${scale})`,
              }}
            />
            <div className="absolute inset-0 rounded-md shadow-[0_0_0_200vmax_oklch(0_0_0/68%)] ring-1 ring-white/80">
              <div
                className={cn(
                  "size-full bg-[linear-gradient(to_right,transparent_33.2%,rgb(255_255_255/0.45)_33.2%,rgb(255_255_255/0.45)_33.4%,transparent_33.4%,transparent_66.6%,rgb(255_255_255/0.45)_66.6%,rgb(255_255_255/0.45)_66.8%,transparent_66.8%),linear-gradient(to_bottom,transparent_33.1%,rgb(255_255_255/0.45)_33.1%,rgb(255_255_255/0.45)_33.5%,transparent_33.5%,transparent_66.5%,rgb(255_255_255/0.45)_66.5%,rgb(255_255_255/0.45)_66.9%,transparent_66.9%)] transition-opacity duration-150",
                  dragging ? "opacity-100" : "opacity-0",
                )}
              />
            </div>
          </div>
        </div>
      </EditorStage>
      <div className="mt-4 grid h-9 shrink-0 grid-cols-[1fr_auto_1fr] items-center gap-4">
        <p className="truncate text-xs text-muted-foreground">
          {t(crop.width < thumbnailMinimumWidth ? "thumbnail.small" : "thumbnail.moveHint")}
        </p>
        <div className="flex items-center gap-2.5 text-muted-foreground">
          <HugeiconsIcon aria-hidden="true" icon={Image01Icon} className="size-3.5" />
          <Slider
            aria-label={t("thumbnail.imageZoom")}
            aria-valuetext={`${Math.round(framing.zoom * 100)}%`}
            className="w-44 [&_[data-slot=slider-range]]:bg-foreground/60 [&_[data-slot=slider-thumb]]:border-foreground/50"
            min={0}
            max={1}
            step={0.01}
            value={[Math.log(framing.zoom) / Math.log(maximumImageZoom)]}
            onValueChange={([position]) =>
              setFraming((current) => zoomFraming(size, current, maximumImageZoom ** position))
            }
          />
          <HugeiconsIcon aria-hidden="true" icon={Image01Icon} className="size-5" />
        </div>
        <p className="truncate text-right text-xs text-muted-foreground">{image.name}</p>
      </div>
    </ThumbnailEditor>
  );
}

/** Resists more the further something is pulled. */
function soften(distance: number) {
  const reach = 160;
  return (distance * reach * 0.55) / (reach + 0.55 * Math.abs(distance));
}
