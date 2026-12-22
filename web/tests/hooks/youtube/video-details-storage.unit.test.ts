import { afterEach, describe, expect, test } from "bun:test";
import {
  readVideoDraft,
  readVideoPreferences,
  removeVideoDraft,
  saveVideoDraft,
  saveVideoPreferences,
} from "@/hooks/youtube/video-details-storage";
import { defaultVideoPreferences } from "@/models/youtube/prefilled-details";
import type { VideoDetails } from "@/models/youtube/youtube-model";

const values = new Map<string, string>();
Object.assign(globalThis, {
  localStorage: {
    getItem: (key: string) => values.get(key) ?? null,
    setItem: (key: string, value: string) => values.set(key, value),
    removeItem: (key: string) => values.delete(key),
  },
});

afterEach(() => values.clear());

const details: VideoDetails = {
  title: "My clear",
  description: "",
  tags: ["ADOFAI"],
  categoryId: "20",
  privacy: "unlisted",
  madeForKids: false,
};

describe("video preferences", () => {
  test("start unlisted in gaming and come back as saved", () => {
    expect(readVideoPreferences()).toEqual(defaultVideoPreferences);
    const saved = { privacy: "public", categoryId: "10", tags: [], levelTags: false } as const;
    saveVideoPreferences({ ...saved, tags: [] });
    expect(readVideoPreferences()).toEqual({ ...saved, tags: [] });
  });

  test("ignore values from elsewhere", () => {
    values.set(
      "tufreplay.youtube-preferences.v1",
      JSON.stringify({ privacy: "friends", categoryId: "999", tags: [1] }),
    );
    expect(readVideoPreferences()).toEqual(defaultVideoPreferences);
    values.set("tufreplay.youtube-preferences.v1", "not json");
    expect(readVideoPreferences()).toEqual(defaultVideoPreferences);
  });
});

describe("video drafts", () => {
  test("keep what was typed for each run until it is removed", () => {
    saveVideoDraft("run-1", details);
    saveVideoDraft("run-2", { ...details, title: "Other" });
    expect(readVideoDraft("run-1")).toEqual(details);
    removeVideoDraft("run-1");
    expect(readVideoDraft("run-1")).toBeNull();
    expect(readVideoDraft("run-2")?.title).toBe("Other");
  });

  test("forget the oldest of many", () => {
    for (let index = 0; index < 25; index++) saveVideoDraft(`run-${index}`, details);
    saveVideoDraft("run-6", { ...details, title: "Edited again" });
    saveVideoDraft("run-25", details);
    expect(readVideoDraft("run-5")).toBeNull();
    expect(readVideoDraft("run-6")?.title).toBe("Edited again");
    expect(readVideoDraft("run-25")).toEqual(details);
  });
});
