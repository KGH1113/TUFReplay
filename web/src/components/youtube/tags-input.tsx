import { Cancel01Icon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { parseTags } from "@/models/youtube/video-details";
import { cn } from "@/shared/lib/cn";

/** Tags as removable chips. A comma or Enter adds what was typed, and so does leaving the field. */
export function TagsInput({
  label,
  tags,
  locked,
  invalid,
  onChange,
}: {
  label: string;
  tags: string[];
  locked: boolean;
  invalid: boolean;
  onChange: (tags: string[]) => void;
}) {
  const { t } = useTranslation("youtube");
  const [typed, setTyped] = useState("");
  const add = (text: string) => {
    setTyped("");
    const added = parseTags(text).filter((tag) => !tags.includes(tag));
    if (added.length) onChange([...tags, ...added]);
  };
  return (
    <div
      className={cn(
        "flex flex-wrap gap-1.5 rounded-md border border-input p-1.5 transition-[background-color,border-color,box-shadow] focus-within:border-ring focus-within:ring-[3px] focus-within:ring-ring/50",
        invalid && "border-destructive",
        locked && "border-transparent bg-foreground/[0.04]",
      )}
    >
      {tags.map((tag) => (
        <span
          key={tag}
          className="inline-flex min-h-6 min-w-0 items-center gap-1 rounded-md bg-secondary pr-1 pl-2 text-xs"
        >
          <span className="min-w-0 break-words">{tag}</span>
          {locked ? (
            <span className="w-1" />
          ) : (
            <button
              type="button"
              aria-label={t("details.removeTag", { tag })}
              onClick={() => onChange(tags.filter((other) => other !== tag))}
              className="grid size-4 shrink-0 place-items-center rounded text-muted-foreground outline-none hover:text-foreground focus-visible:ring-2 focus-visible:ring-ring"
            >
              <HugeiconsIcon aria-hidden="true" icon={Cancel01Icon} size={11} strokeWidth={2.2} />
            </button>
          )}
        </span>
      ))}
      {locked ? null : (
        <input
          aria-label={label}
          value={typed}
          placeholder={t("details.addTag")}
          autoComplete="off"
          onChange={(event) =>
            /[,\n]/.test(event.target.value)
              ? add(event.target.value)
              : setTyped(event.target.value)
          }
          onBlur={() => add(typed)}
          onKeyDown={(event) => {
            // Enter also ends a Korean syllable that is still being typed.
            if (event.nativeEvent.isComposing) return;
            if (event.key === "Enter") {
              event.preventDefault();
              add(typed);
            } else if (event.key === "Backspace" && !typed && tags.length)
              onChange(tags.slice(0, -1));
          }}
          className="h-6 min-w-20 flex-1 bg-transparent px-1 text-xs outline-none placeholder:text-muted-foreground"
        />
      )}
    </div>
  );
}
