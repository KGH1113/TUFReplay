import type { TFunction } from "i18next";
import type { ActivityRun, LevelMetadata } from "@/models/activity/activity-model";
import { describeLevel } from "@/models/activity/level-description";
import { runEndPercent, runOutcome, runStartPercent } from "@/models/activity/run-progress";
import { runSpeedPercent } from "@/models/activity/run-speed";
import { formatXAccuracy } from "@/models/activity/x-accuracy";
import { parseTags, tagsLength, videoDetailsLimits } from "@/models/youtube/video-details";
import type { VideoDetails, VideoPrivacy } from "@/models/youtube/youtube-model";

/** YouTube's own category numbers: gaming, music, entertainment, people and blogs. */
export const videoCategories = ["20", "10", "24", "22"] as const;

/** What someone chose last time and most likely wants again. */
export interface VideoPreferences {
  privacy: VideoPrivacy;
  categoryId: string;
  /** Tags that fit any level. Null until some were sent, so the usual ones are offered. */
  tags: string[] | null;
  /** Whether the level's own tags, such as the song, are added. */
  levelTags: boolean;
}

export const defaultVideoPreferences: VideoPreferences = {
  privacy: "unlisted",
  categoryId: videoCategories[0],
  tags: null,
  levelTags: true,
};

/** Enough for any real name, and short enough that a description always fits. */
const maximumNameLength = 200;
const maximumTagLength = 60;

/** Everything YouTube asks for, filled in from the level and the run. Always valid as it is. */
export function prefillVideoDetails({
  run,
  metadata,
  preferences,
  t,
  activityT,
  locale,
  timeZone,
}: {
  run: ActivityRun;
  metadata: LevelMetadata;
  preferences: VideoPreferences;
  t: TFunction<"youtube">;
  activityT: TFunction<"activity">;
  locale: string;
  timeZone?: string;
}): VideoDetails {
  const song = plainName(describeLevel(metadata, activityT).name);
  const artist = plainName(metadata.artist);
  const creator = plainName(metadata.creator);
  const difficulty = shorten(plainName(metadata.difficulty), 20);
  const accuracy = run.xAccuracy === null ? null : formatXAccuracy(run.xAccuracy, locale);

  const start = runStartPercent(run);
  const end = runEndPercent(run);
  const result =
    runOutcome(run) === "clear"
      ? [accuracy, t("prefill.clear")].filter(Boolean).join(" ")
      : start > 0
        ? `${start}→${end}%`
        : `${end}%`;

  const songLine = artist ? t("prefill.song", { artist, song }) : song;
  const pitch = runSpeedPercent(run);
  const played = new Date(run.startedAtUtc);
  const description = [
    [
      creator ? t("prefill.credits", { song: songLine, creator }) : songLine,
      metadata.levelId === null
        ? null
        : [`TUF #${metadata.levelId}`, difficulty].filter(Boolean).join(" · "),
      metadata.levelId === null ? null : `https://tuforums.com/levels/${metadata.levelId}`,
    ],
    [
      [
        accuracy === null ? null : t("prefill.accuracy", { accuracy }),
        pitch === null ? null : t("prefill.pitch", { pitch }),
        run.judgmentDifficulty ? activityT(`run.difficultyName.${run.judgmentDifficulty}`) : null,
      ]
        .filter(Boolean)
        .join(" · "),
      Number.isNaN(played.getTime())
        ? null
        : t("prefill.played", {
            date: played.toLocaleDateString(locale, { dateStyle: "medium", timeZone }),
          }),
    ],
    [t("prefill.recordedWith")],
  ];

  return {
    title: fitTitle(t("prefill.game"), artist, song, difficulty, result),
    description: description
      .map((lines) => lines.filter(Boolean).join("\n"))
      .filter(Boolean)
      .join("\n\n"),
    tags: fitTags([
      ...(preferences.tags ?? parseTags(t("prefill.tags"))),
      ...(preferences.levelTags ? levelTags(metadata) : []),
    ]),
    categoryId: preferences.categoryId,
    privacy: preferences.privacy,
    madeForKids: false,
  };
}

/** The choices to offer next time. The level's own tags stay behind, because the next level differs. */
export function nextVideoPreferences(
  sent: VideoDetails,
  metadata: LevelMetadata | null,
  previous: VideoPreferences,
): VideoPreferences {
  const own = metadata ? levelTags(metadata) : [];
  return {
    privacy: sent.privacy,
    categoryId: sent.categoryId,
    tags: sent.tags.filter((tag) => !own.includes(tag)),
    levelTags: own.length ? own.some((tag) => sent.tags.includes(tag)) : previous.levelTags,
  };
}

function levelTags(metadata: LevelMetadata) {
  return [metadata.name, metadata.artist, metadata.levelId === null ? "" : "TUF"]
    .map((name) => plainName(name).replaceAll(",", " ").replace(/\s+/g, " ").trim())
    .filter((name) => name && name.length <= maximumTagLength);
}

function fitTags(tags: string[]) {
  const fitting: string[] = [];
  for (const tag of new Set(tags.map(plainName).filter(Boolean)))
    if (tagsLength([...fitting, tag]) <= videoDetailsLimits.tagsLength) fitting.push(tag);
  return fitting;
}

/** Long names give way, so the difficulty and the result always stay. */
function fitTitle(game: string, artist: string, song: string, difficulty: string, result: string) {
  const titled = (name: string) =>
    [game, name, difficulty && `(${difficulty})`, result].filter(Boolean).join(" ");
  const room = videoDetailsLimits.titleLength - (titled("?").length - 1);
  if (!artist) return titled(shorten(song, room));
  const between = " - ";
  const shortArtist = shorten(artist, Math.max(24, room - between.length - song.length));
  return titled(
    `${shortArtist}${between}${shorten(song, room - between.length - shortArtist.length)}`,
  );
}

/** One line without what YouTube refuses. Names like "<3" keep their look with similar signs. */
function plainName(name: string) {
  const line = name
    .replace(/[\p{Cc}\p{Zl}\p{Zp}\p{Cs}]/gu, " ")
    .replaceAll("<", "‹")
    .replaceAll(">", "›")
    .replace(/\s+/g, " ")
    .trim();
  return shorten(line, maximumNameLength);
}

function shorten(text: string, length: number) {
  if (text.length <= length) return text;
  // Never leaves half of a character that takes two places, such as an emoji.
  const cut = text.slice(0, length - 1).replace(/\p{Cs}$/u, "");
  return `${cut.trimEnd()}…`;
}
