import { Alert02Icon, Loading03Icon, Tick02Icon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { ProgressRing } from "@/components/shell/progress-ring";
import type { SetupStepState } from "@/models/downloads/orbit-render-setup";
import { cn } from "@/shared/lib/cn";

/** One step of a guided setup. The step you are on stands out and finished steps are ticked. */
export function SetupStep({
  index,
  state,
  progress,
  progressLabel,
  title,
  last = false,
  children,
}: {
  index: number;
  state: SetupStepState;
  /** Percent, for a step that fills up while it works. */
  progress?: number;
  progressLabel?: string;
  title: string;
  last?: boolean;
  children: ReactNode;
}) {
  const { t } = useTranslation("downloads");
  return (
    <li
      aria-current={state === "upcoming" || state === "done" ? undefined : "step"}
      className={cn("relative flex gap-3.5", !last && "pb-5")}
    >
      {last ? null : (
        <span
          aria-hidden="true"
          className={cn(
            "absolute top-8 bottom-1 left-3.5 w-px -translate-x-1/2 transition-colors duration-300",
            state === "done" ? "bg-primary/50" : "bg-border",
          )}
        />
      )}
      <StepMarker index={index} state={state} progress={progress} label={progressLabel} />
      <div className="min-w-0 flex-1 space-y-1 pt-1">
        <p
          className={cn(
            "text-sm leading-5 font-medium transition-colors duration-300",
            state === "upcoming" && "text-muted-foreground",
          )}
        >
          {title}
          <span className="sr-only"> · {t(`setup.state.${state}`)}</span>
        </p>
        <div
          className={cn(
            "space-y-1 text-xs leading-relaxed text-muted-foreground",
            state === "upcoming" && "text-muted-foreground/80",
          )}
        >
          {children}
        </div>
      </div>
    </li>
  );
}

/** A number, a tick, a spinner, a warning, or while downloading, a ring that fills up. */
export function StepMarker({
  index,
  state,
  progress,
  label,
  className,
}: {
  index: number;
  state: SetupStepState;
  progress?: number;
  label?: string;
  className?: string;
}) {
  const base = cn(
    "flex size-7 shrink-0 items-center justify-center rounded-full text-xs font-semibold tabular-nums transition-colors duration-300",
    className,
  );
  if (state === "working" && progress !== undefined)
    return (
      <span
        role="progressbar"
        aria-label={label}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={Math.round(progress)}
        className={cn(base, "text-primary")}
      >
        <ProgressRing percent={progress} />
      </span>
    );
  return (
    <span
      aria-hidden="true"
      className={cn(
        base,
        state === "upcoming" && "border border-border text-muted-foreground",
        state === "current" && "bg-primary text-primary-foreground",
        (state === "working" || state === "done") && "bg-primary/15 text-primary",
        state === "attention" && "bg-destructive/15 text-destructive",
      )}
    >
      {state === "done" ? (
        <HugeiconsIcon icon={Tick02Icon} size={15} strokeWidth={2.25} />
      ) : state === "working" ? (
        <HugeiconsIcon
          icon={Loading03Icon}
          size={15}
          strokeWidth={2}
          className="animate-spin motion-reduce:animate-none"
        />
      ) : state === "attention" ? (
        <HugeiconsIcon icon={Alert02Icon} size={15} strokeWidth={2} />
      ) : (
        index
      )}
    </span>
  );
}
