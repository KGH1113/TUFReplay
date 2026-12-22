import {
  defaultVideoPreferences,
  type VideoPreferences,
  videoCategories,
} from "@/models/youtube/prefilled-details";
import type { VideoDetails } from "@/models/youtube/youtube-model";
import { videoDetailsSchema, videoPrivacySchema } from "@/schemas/youtube/youtube-schema";

const preferencesKey = "tufreplay.youtube-preferences.v1";
const draftsKey = "tufreplay.youtube-drafts.v1";
const maximumDrafts = 20;

export function readVideoPreferences(): VideoPreferences {
  const saved = read(preferencesKey);
  const privacy = videoPrivacySchema.safeParse(saved.privacy);
  const tags = saved.tags;
  return {
    privacy: privacy.success ? privacy.data : defaultVideoPreferences.privacy,
    categoryId:
      videoCategories.find((id) => id === saved.categoryId) ?? defaultVideoPreferences.categoryId,
    tags:
      Array.isArray(tags) && tags.every((tag): tag is string => typeof tag === "string")
        ? tags
        : defaultVideoPreferences.tags,
    levelTags: saved.levelTags !== false,
  };
}

export function saveVideoPreferences(preferences: VideoPreferences) {
  write(preferencesKey, preferences);
}

/** What was typed for a run and not uploaded yet. */
export function readVideoDraft(runId: string): VideoDetails | null {
  const draft = videoDetailsSchema.safeParse(read(draftsKey)[runId]);
  return draft.success ? draft.data : null;
}

export function saveVideoDraft(runId: string, details: VideoDetails) {
  const { [runId]: _replaced, ...others } = read(draftsKey);
  // The oldest go first, so drafts of runs that were never uploaded do not pile up.
  const kept = Object.entries(others).slice(1 - maximumDrafts);
  write(draftsKey, Object.fromEntries([...kept, [runId, details]]));
}

export function removeVideoDraft(runId: string) {
  const { [runId]: removed, ...others } = read(draftsKey);
  if (removed) write(draftsKey, others);
}

function read(key: string): Record<string, unknown> {
  try {
    const saved: unknown = JSON.parse(localStorage.getItem(key) ?? "null");
    return saved && typeof saved === "object" && !Array.isArray(saved)
      ? (saved as Record<string, unknown>)
      : {};
  } catch {
    return {};
  }
}

function write(key: string, value: unknown) {
  try {
    localStorage.setItem(key, JSON.stringify(value));
  } catch {
    // Uploading works without browser storage; only the memory of it is lost.
  }
}
