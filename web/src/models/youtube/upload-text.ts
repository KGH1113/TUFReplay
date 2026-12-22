import type { TFunction } from "i18next";
import { nextQuotaReset } from "@/models/youtube/quota-reset";

/** "About 3 min left", or without "about" where there is little room. Null while nobody can tell. */
export function formatTimeLeft(
  seconds: number | null,
  t: TFunction<"youtube">,
  key: "left" | "leftShort" = "left",
): string | null {
  if (seconds === null || !Number.isFinite(seconds)) return null;
  if (seconds < 20) return t("status.soon");
  const minutes = Math.max(1, Math.round(seconds / 60));
  return t(`status.${key}`, {
    time:
      minutes < 60
        ? t("status.minutes", { minutes })
        : t("status.hours", { hours: Math.floor(minutes / 60), minutes: minutes % 60 }),
  });
}

/** When uploads open again, in this computer's time: "today at 5:00 PM". */
export function formatQuotaReset(
  t: TFunction<"youtube">,
  locale: string,
  now: Date = new Date(),
  timeZone?: string,
): string {
  const reset = nextQuotaReset(now);
  const time = reset.toLocaleTimeString(locale, { hour: "numeric", minute: "2-digit", timeZone });
  const day = (date: Date) => date.toLocaleDateString("en-CA", { timeZone });
  return t(day(reset) === day(now) ? "time.today" : "time.tomorrow", { time });
}

/** Whole megabytes, the same size on both sides of "173 / 412 MB". */
export function megabytes(bytes: number, locale: string) {
  return Math.round(bytes / 1024 ** 2).toLocaleString(locale);
}
