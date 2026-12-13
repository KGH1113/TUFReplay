import { useLayoutEffect, useRef, useState } from "react";
import { cn } from "@/shared/lib/cn";
import { readTypedNumber, splitAroundNumber } from "@/shared/lib/typed-number";
import { Input } from "@/shared/ui/input";

/** True for a typed number, where Esc only puts the value back and the dialog stays open. */
export function isTypedNumber(target: EventTarget | null) {
  return target instanceof HTMLElement && target.dataset.typedNumber !== undefined;
}

/** A number that reads as text and can be typed over. Enter or leaving keeps it; Esc puts it back. */
export function TypedNumber({
  value,
  editValue = value,
  label,
  signed,
  disabled,
  className,
  onCommit,
}: {
  /** The text shown at rest. */
  value: string;
  /** The text to type over, when it differs from what is shown, such as "" for "Keep forever". */
  editValue?: string;
  label: string;
  /** Takes a leading + or -. */
  signed?: boolean;
  disabled?: boolean;
  className?: string;
  onCommit: (value: number) => void;
}) {
  const [typing, setTyping] = useState<string | null>(null);
  const puttingBack = useRef(false);
  const field = useRef<HTMLInputElement>(null);
  // Set on focus: select the whole number once it is in the field, and keep the click
  // that focused it from putting the caret back in the middle.
  const selecting = useRef(false);
  const text = typing ?? value;
  useLayoutEffect(() => {
    if (typing !== null && selecting.current) field.current?.select();
  }, [typing]);
  return (
    // The hidden copy of the text sizes the field, so words in any script fit.
    <span className="inline-grid align-baseline">
      <span
        aria-hidden="true"
        className="invisible col-start-1 row-start-1 border border-transparent py-0.5 pr-[calc(0.25rem+2px)] pl-1 whitespace-pre"
      >
        {text || " "}
      </span>
      <Input
        ref={field}
        type="text"
        // The hidden copy sets the width, not the field's own default size.
        size={1}
        inputMode={signed ? "text" : "decimal"}
        aria-label={label}
        data-typed-number=""
        value={text}
        disabled={disabled}
        className={cn(
          "col-start-1 row-start-1 h-auto w-full min-w-0 rounded-md border-transparent bg-transparent px-1 py-0.5 text-right text-[length:inherit] text-foreground tabular-nums shadow-none hover:bg-muted focus-visible:border-ring focus-visible:bg-background focus-visible:ring-2 disabled:hover:bg-transparent",
          className,
        )}
        onFocus={(event) => {
          puttingBack.current = false;
          selecting.current = true;
          setTyping(editValue);
          event.currentTarget.select();
        }}
        onMouseUp={(event) => {
          if (selecting.current) event.preventDefault();
          selecting.current = false;
        }}
        onChange={(event) => {
          selecting.current = false;
          setTyping(event.target.value);
        }}
        onKeyDown={(event) => {
          if (event.key === "Enter") event.currentTarget.blur();
          if (event.key === "Escape") {
            puttingBack.current = true;
            event.currentTarget.blur();
          }
        }}
        onBlur={() => {
          selecting.current = false;
          const typed = typing === null ? null : readTypedNumber(typing, { signed });
          if (!puttingBack.current && typed !== null) onCommit(typed);
          setTyping(null);
        }}
      />
    </span>
  );
}

/**
 * A slider's shown value, such as "+12 ms", with only its number typed over. A value
 * shown as a word, such as "Keep forever", is typed over as a whole.
 */
export function TypedSliderValue({
  text,
  value,
  editValue,
  label,
  disabled,
  className,
  inputClassName,
  onCommit,
}: {
  text: string;
  value: number;
  /** What to type over when the value is shown as a word; the number by default. */
  editValue?: string;
  label: string;
  disabled?: boolean;
  className?: string;
  inputClassName?: string;
  onCommit: (value: number) => void;
}) {
  const parts = splitAroundNumber(text, value);
  return (
    <span className={cn("whitespace-nowrap", className)}>
      {parts?.before}
      <TypedNumber
        value={parts?.number ?? text}
        editValue={parts ? parts.number : (editValue ?? String(value))}
        label={label}
        // A sign typed past the slider's range only lands on its end.
        signed
        disabled={disabled}
        className={inputClassName}
        onCommit={onCommit}
      />
      {parts?.after}
    </span>
  );
}
