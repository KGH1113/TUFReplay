import { cn } from "@/shared/lib/cn";

const radius = 12;
const length = 2 * Math.PI * radius;

/** Progress as a ring that fills clockwise, in the current text color. */
export function ProgressRing({
  percent,
  strokeWidth = 2.5,
  className,
}: {
  percent: number;
  /** Out of 28, the size of the drawing. Small rings need a thicker line. */
  strokeWidth?: number;
  className?: string;
}) {
  const circle = { cx: 14, cy: 14, r: radius, fill: "none", stroke: "currentColor", strokeWidth };
  return (
    <svg viewBox="0 0 28 28" aria-hidden="true" className={cn("size-7 -rotate-90", className)}>
      <circle {...circle} strokeOpacity={0.2} />
      <circle
        {...circle}
        strokeLinecap="round"
        strokeDasharray={length}
        strokeDashoffset={length * (1 - percent / 100)}
        className="transition-[stroke-dashoffset] duration-300 ease-out motion-reduce:transition-none"
      />
    </svg>
  );
}
