import { beforeAll, describe, expect, test } from "bun:test";
import i18n, { initializeI18n } from "@/i18n/i18n";
import type { ActivityRun, LevelMetadata } from "@/models/activity/activity-model";
import {
  defaultVideoPreferences,
  nextVideoPreferences,
  prefillVideoDetails,
} from "@/models/youtube/prefilled-details";
import { videoDetailsProblems } from "@/models/youtube/video-details";

beforeAll(initializeI18n);

const cry: LevelMetadata = {
  levelId: 871,
  artist: "Xtrullor",
  name: "Cry",
  creator: "-K",
  difficulty: "G7",
  difficultyIconUrl: "",
  source: "tuf",
};
const clear = {
  result: "cleared",
  startTile: 0,
  lastTile: 1_865,
  floorCount: 1_865,
  noFailMode: false,
  judgmentCounts: {},
  effectivePitch: 1,
  levelPitchPercent: 100,
  xAccuracy: 1,
  judgmentDifficulty: "Strict",
  startedAtUtc: "2026-07-13T01:21:00.000Z",
} as unknown as ActivityRun;

function prefill({ run = {}, level = {}, language = "en" as "en" | "ko", preferences = {} } = {}) {
  return prefillVideoDetails({
    run: { ...clear, ...run },
    metadata: { ...cry, ...level },
    preferences: { ...defaultVideoPreferences, ...preferences },
    t: i18n.getFixedT(language, "youtube"),
    activityT: i18n.getFixedT(language, "activity"),
    locale: language,
    timeZone: "Asia/Seoul",
  });
}

describe("prefilled video details", () => {
  test("names the level, its difficulty and the clear", () => {
    expect(prefill()).toEqual({
      title: "[ADOFAI] Xtrullor - Cry (G7) 100.00% Clear",
      description: [
        "Cry by Xtrullor, chart by -K",
        "TUF #871 · G7",
        "https://tuforums.com/levels/871",
        "",
        "X-Accuracy 100.00% · Pitch 100% · Strict",
        "Played Jul 13, 2026",
        "",
        "Recorded with TUFReplay",
      ].join("\n"),
      tags: ["ADOFAI", "A Dance of Fire and Ice", "Cry", "Xtrullor", "TUF"],
      categoryId: "20",
      privacy: "unlisted",
      madeForKids: false,
    });
  });

  test("speaks Korean with the game's own terms", () => {
    const details = prefill({ language: "ko" });
    expect(details.title).toBe("[얼불춤] Xtrullor - Cry (G7) 100.00% 클리어");
    expect(details.description).toContain("Xtrullor - Cry, 제작 -K");
    expect(details.description).toContain("절대정확도 100.00% · 피치 100% · 엄격함");
    expect(details.description).toEndWith("TUFReplay로 기록했어요");
    expect(details.tags).toEqual(["얼불춤", "ADOFAI", "Cry", "Xtrullor", "TUF"]);
  });

  test("never calls a run a clear that was none", () => {
    const failed = { result: "failed", startTile: 466, lastTile: 616 };
    expect(prefill({ run: failed }).title).toBe("[ADOFAI] Xtrullor - Cry (G7) 24→33%");
    expect(prefill({ run: { ...failed, startTile: 0 } }).title).toEndWith("(G7) 33%");
    // Slowed down below the level's own speed.
    expect(prefill({ run: { effectivePitch: 0.75 } }).title).toEndWith("(G7) 100%");
  });

  test("leaves out what is not known", () => {
    const details = prefill({
      run: { xAccuracy: null, judgmentDifficulty: null, startedAtUtc: "?" },
      level: { levelId: null, artist: "", name: "", creator: "", difficulty: "" },
    });
    expect(details.title).toBe("[ADOFAI] Custom level Clear");
    expect(details.description).toBe("Custom level\n\nPitch 100%\n\nRecorded with TUFReplay");
    expect(details.tags).toEqual(["ADOFAI", "A Dance of Fire and Ice"]);
  });

  test("keeps the difficulty and the result when names are too long", () => {
    const title = prefill({ level: { artist: "A".repeat(90), name: "S".repeat(90) } }).title;
    expect(title).toHaveLength(100);
    expect(title).toStartWith(`[ADOFAI] ${"A".repeat(23)}… - S`);
    expect(title).toEndWith("… (G7) 100.00% Clear");
  });

  test.each([
    ["angle brackets", "<3 <b>LOVE</b> >_<"],
    ["emoji", "🔥".repeat(120)],
    ["long Korean", "가나다".repeat(4_000)],
    ["line breaks and control characters", "one\ntwo\u0000\u2028three"],
    ["half of an emoji", `\ud83d${"x".repeat(150)}\ud83d`],
    ["commas", "a,b,,c, d"],
    ["translation syntax", "{{song}} $t(prefill.game)"],
    ["only spaces", "   "],
  ])("is always valid: %s", (_name, text) => {
    for (const language of ["en", "ko"] as const) {
      const details = prefill({
        language,
        level: { artist: text, name: text, creator: text, difficulty: text },
        preferences: { tags: Array.from({ length: 60 }, (_, index) => `${text}${index}`) },
      });
      expect(videoDetailsProblems(details)).toEqual({});
      expect(details.title + details.description).not.toMatch(/\p{Cs}/u);
      expect(details.title).not.toMatch(/[\p{Cc}\p{Zl}]/u);
    }
  });
});

describe("video preferences", () => {
  test("remember general tags and leave the level's own behind", () => {
    const sent = {
      ...prefill(),
      privacy: "public" as const,
      categoryId: "10",
      tags: ["ADOFAI", "Cry", "my series"],
    };
    const next = nextVideoPreferences(sent, cry, defaultVideoPreferences);
    expect(next).toEqual({
      privacy: "public",
      categoryId: "10",
      tags: ["ADOFAI", "my series"],
      levelTags: true,
    });
    const other = prefill({ level: { name: "Rave Girls" }, preferences: next });
    expect(other.tags).toEqual(["ADOFAI", "my series", "Rave Girls", "Xtrullor", "TUF"]);
    expect(other.privacy).toBe("public");
  });

  test("stop adding the level's tags once all of them were removed", () => {
    const next = nextVideoPreferences(
      { ...prefill(), tags: ["ADOFAI"] },
      cry,
      defaultVideoPreferences,
    );
    expect(prefill({ preferences: next }).tags).toEqual(["ADOFAI"]);
  });
});
