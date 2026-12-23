import { Loading03Icon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import { type ReactNode, useEffect, useRef } from "react";
import { useTranslation } from "react-i18next";
import { Button } from "@/shared/ui/button";

/**
 * Lies over the whole upload window while its thumbnail is made, with the window's own places for
 * the title and the buttons, so the window neither grows nor moves.
 */
export function ThumbnailEditor({
  title,
  about,
  confirm,
  busy,
  disabled,
  failed,
  onConfirm,
  onCancel,
  children,
}: {
  title: string;
  about: ReactNode;
  confirm: string;
  busy: boolean;
  disabled: boolean;
  /** The picture could not be saved. */
  failed: boolean;
  onConfirm: () => void;
  onCancel: () => void;
  children: ReactNode;
}) {
  const { t } = useTranslation("youtube");
  const editor = useRef<HTMLElement>(null);
  // The keys work at once on what the editor is about.
  useEffect(() => {
    editor.current
      ?.querySelector<HTMLElement>("[data-editor-focus]")
      ?.focus({ preventScroll: true });
  }, []);
  return (
    <section
      ref={editor}
      aria-label={title}
      className="absolute inset-0 z-20 flex flex-col rounded-2xl bg-popover motion-safe:animate-in motion-safe:duration-300 motion-safe:ease-out-quint motion-safe:fade-in-0 motion-safe:zoom-in-[0.985]"
    >
      <div className="shrink-0 space-y-2 px-6 pt-6 pb-4">
        <h3 className="text-lg font-semibold">{title}</h3>
        <p className="truncate text-sm text-muted-foreground">{about}</p>
      </div>
      <div className="flex min-h-0 flex-1 flex-col px-6 pb-6">{children}</div>
      <div className="flex shrink-0 flex-wrap items-center justify-end gap-x-4 gap-y-3 rounded-b-2xl border-t border-border bg-muted/20 px-6 py-4">
        {failed ? (
          <p role="alert" className="min-w-0 flex-1 text-xs leading-snug text-warning">
            {t("thumbnail.makeFailed")}
          </p>
        ) : null}
        <div className="flex min-h-9 shrink-0 gap-2">
          <Button variant="ghost" onClick={onCancel}>
            {t("actions.cancel")}
          </Button>
          <Button disabled={disabled || busy} onClick={onConfirm}>
            {busy ? (
              <HugeiconsIcon
                aria-hidden="true"
                icon={Loading03Icon}
                className="size-4 animate-spin motion-reduce:animate-none"
              />
            ) : null}
            {confirm}
          </Button>
        </div>
      </div>
    </section>
  );
}

/** Where the picture is shown while it is chosen: as large as fits, on black. */
export function EditorStage({ children }: { children: ReactNode }) {
  return (
    <div className="relative min-h-40 flex-1 overflow-hidden rounded-xl bg-black text-white [container-type:size]">
      {children}
    </div>
  );
}
