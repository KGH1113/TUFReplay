import { type ReactNode, useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ChoiceCards } from "@/components/render/render-option-controls";
import { TagsInput } from "@/components/youtube/tags-input";
import { videoCategories } from "@/models/youtube/prefilled-details";
import {
  descriptionBytes,
  tagsLength,
  type VideoDetailsField,
  videoDetailsLimits,
  videoDetailsProblems,
} from "@/models/youtube/video-details";
import type { VideoDetails, VideoPrivacy } from "@/models/youtube/youtube-model";
import { cn } from "@/shared/lib/cn";
import { Button } from "@/shared/ui/button";
import { DetailsToggle } from "@/shared/ui/details-toggle";
import { NativeSelect, NativeSelectOption } from "@/shared/ui/native-select";
import { Switch } from "@/shared/ui/switch";
import { Textarea } from "@/shared/ui/textarea";

const lockedField =
  "read-only:border-transparent read-only:bg-foreground/[0.04] read-only:shadow-none";

/**
 * What goes to YouTube, exactly as written. Limits speak up beside a field's name before they are
 * reached, so no field ever moves. Once sent, the same fields show what went out.
 */
export function VideoDetailsForm({
  details,
  locked,
  shownPrivacy,
  rejected,
  onChange,
}: {
  details: VideoDetails;
  locked: boolean;
  /** Who can really watch, once YouTube has said so. */
  shownPrivacy: VideoPrivacy;
  /** The field YouTube refused, until it changes. */
  rejected: VideoDetailsField | null;
  onChange: (change: Partial<VideoDetails>) => void;
}) {
  const { t } = useTranslation("youtube");
  const id = useId();
  const scroll = useRef<HTMLDivElement>(null);
  const title = useRef<HTMLTextAreaElement>(null);
  const [scrolled, setScrolled] = useState(false);
  const [more, setMore] = useState(rejected === "tags");
  const problems = videoDetailsProblems(details);
  const invalid = (field: VideoDetailsField) =>
    Boolean(problems[field] && problems[field] !== "empty") || rejected === field;

  // The title grows to show all of itself. The description gives up the space, so the window stays.
  // biome-ignore lint/correctness/useExhaustiveDependencies: The text decides the height.
  useLayoutEffect(() => {
    const field = title.current;
    if (!field) return;
    field.style.height = "auto";
    field.style.height = `${field.scrollHeight + 2}px`;
  }, [details.title]);

  useEffect(() => {
    if (rejected === "tags") setMore(true);
    else if (rejected === "title") title.current?.focus();
  }, [rejected]);

  useEffect(() => {
    if (!more) return;
    const reduced = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    const frame = requestAnimationFrame(() =>
      scroll.current?.scrollTo({
        top: scroll.current.scrollHeight,
        behavior: reduced ? "auto" : "smooth",
      }),
    );
    return () => cancelAnimationFrame(frame);
  }, [more]);

  const note = (field: VideoDetailsField, over: number, count: string | null) => (
    <FieldNote
      problem={problems[field] ?? null}
      over={over}
      count={count}
      rejected={rejected === field}
      onRemoveAngleBrackets={() => {
        const clean = (text: string) => text.replace(/[<>]/g, "");
        onChange(
          field === "tags"
            ? { tags: details.tags.map(clean).filter(Boolean) }
            : { [field]: clean(details[field]) },
        );
      }}
    />
  );
  const bytes = descriptionBytes(details.description);
  const tagsTotal = tagsLength(details.tags);

  return (
    <div
      ref={scroll}
      onScroll={(event) => setScrolled(event.currentTarget.scrollTop > 4)}
      className={cn(
        "scrollbar-thin -mx-1 flex h-full flex-col gap-4 px-1 md:overflow-y-auto",
        scrolled && "md:[mask-image:linear-gradient(to_bottom,transparent,black_1.25rem)]",
      )}
    >
      <Field
        id={`${id}-title`}
        label={t("details.title")}
        note={note(
          "title",
          details.title.length - videoDetailsLimits.titleLength,
          details.title.length >= 80
            ? `${details.title.length} / ${videoDetailsLimits.titleLength}`
            : null,
        )}
      >
        <Textarea
          ref={title}
          id={`${id}-title`}
          rows={1}
          spellCheck={false}
          autoComplete="off"
          readOnly={locked}
          aria-invalid={invalid("title")}
          className={cn("scrollbar-none max-h-[4.75rem] leading-5", lockedField)}
          value={details.title}
          onKeyDown={(event) => {
            if (event.key === "Enter") event.preventDefault();
          }}
          onChange={(event) => onChange({ title: event.target.value.replace(/\s*\n\s*/g, " ") })}
        />
      </Field>
      <Field
        id={`${id}-description`}
        label={t("details.description")}
        note={note(
          "description",
          overBytes(details.description, bytes),
          bytes >= 4_000
            ? `${bytes.toLocaleString()} / ${videoDetailsLimits.descriptionBytes.toLocaleString()}`
            : null,
        )}
        className="min-h-40 flex-1 md:min-h-20"
      >
        <Textarea
          id={`${id}-description`}
          spellCheck={false}
          readOnly={locked}
          aria-invalid={invalid("description")}
          className={cn("scrollbar-thin min-h-0 flex-1 leading-relaxed", lockedField)}
          value={details.description}
          onChange={(event) => onChange({ description: event.target.value })}
        />
      </Field>
      <Field
        label={t("details.privacy")}
        note={
          shownPrivacy === "private" && !locked ? (
            <span className="truncate text-xs text-muted-foreground">
              {t("details.privateTuf")}
            </span>
          ) : null
        }
      >
        <ChoiceCards
          label={t("details.privacy")}
          className="grid-cols-3"
          locked={locked}
          value={shownPrivacy}
          choices={(["public", "unlisted", "private"] as const).map((privacy) => ({
            value: privacy,
            title: t(`details.${privacy}`),
            detail: t(`details.${privacy}About`),
          }))}
          onChange={(privacy) => onChange({ privacy })}
        />
      </Field>
      <DetailsToggle
        label={t("details.more")}
        open={more}
        onOpenChange={setMore}
        className="shrink-0 pb-0.5"
      >
        <div className="space-y-3.5 pt-1">
          <Field
            label={t("details.tags")}
            note={note(
              "tags",
              tagsTotal - videoDetailsLimits.tagsLength,
              tagsTotal >= 400 ? `${tagsTotal} / ${videoDetailsLimits.tagsLength}` : null,
            )}
          >
            <TagsInput
              label={t("details.addTag")}
              tags={details.tags}
              locked={locked}
              invalid={invalid("tags")}
              onChange={(tags) => onChange({ tags })}
            />
          </Field>
          <div className="flex min-h-9 items-center justify-between gap-4">
            <label htmlFor={`${id}-category`} className="text-sm">
              {t("details.category")}
            </label>
            <NativeSelect
              id={`${id}-category`}
              className="h-8 w-auto bg-popover"
              disabled={locked}
              value={details.categoryId}
              onChange={(event) => onChange({ categoryId: event.target.value })}
            >
              {videoCategories.map((category) => (
                <NativeSelectOption key={category} value={category}>
                  {t(`details.categories.${category}`)}
                </NativeSelectOption>
              ))}
            </NativeSelect>
          </div>
          <div className="flex items-center justify-between gap-4">
            <label htmlFor={`${id}-kids`} className="space-y-0.5">
              <span className="block text-sm">{t("details.madeForKids")}</span>
              <span className="block text-xs text-muted-foreground">
                {t("details.madeForKidsAbout")}
              </span>
            </label>
            <Switch
              id={`${id}-kids`}
              disabled={locked}
              checked={details.madeForKids}
              onCheckedChange={(madeForKids) => onChange({ madeForKids })}
            />
          </div>
        </div>
      </DetailsToggle>
    </div>
  );
}

function Field({
  id,
  label,
  note,
  className,
  children,
}: {
  id?: string;
  label: string;
  note: ReactNode;
  className?: string;
  children: ReactNode;
}) {
  const Label = id ? "label" : "span";
  return (
    <div className={cn("flex shrink-0 flex-col gap-2", className)}>
      <div className="flex h-5 items-baseline justify-between gap-3">
        <Label htmlFor={id} className="shrink-0 text-sm font-medium">
          {label}
        </Label>
        {note}
      </div>
      {children}
    </div>
  );
}

function FieldNote({
  problem,
  over,
  count,
  rejected,
  onRemoveAngleBrackets,
}: {
  problem: "empty" | "tooLong" | "angleBracket" | null;
  /** How many characters have to go. */
  over: number;
  /** How much is used, shown once the limit comes near. */
  count: string | null;
  rejected: boolean;
  onRemoveAngleBrackets: () => void;
}) {
  const { t } = useTranslation("youtube");
  if (!problem && !rejected)
    return count ? (
      <span className="text-xs text-muted-foreground tabular-nums">{count}</span>
    ) : null;
  return (
    <span role="alert" className="flex min-w-0 items-baseline gap-1.5 text-xs text-destructive">
      {problem === "tooLong" ? (
        t("details.tooLong", { count: over })
      ) : problem === "angleBracket" ? (
        <>
          {t("details.angleBrackets")}
          <Button
            type="button"
            variant="link"
            className="h-auto p-0 text-xs text-destructive underline"
            onClick={onRemoveAngleBrackets}
          >
            {t("details.removeAngleBrackets")}
          </Button>
        </>
      ) : (
        t(problem === "empty" ? "details.empty" : "details.rejected")
      )}
    </span>
  );
}

/** YouTube counts bytes, people count characters: about how many of theirs have to go. */
function overBytes(text: string, bytes: number) {
  const over = bytes - videoDetailsLimits.descriptionBytes;
  return over > 0 ? Math.ceil((over * text.length) / bytes) : 0;
}
