import type { VideoDetails } from "@/models/youtube/youtube-model";

/** YouTube's limits. The mod checks the same ones before it sends anything. */
export const videoDetailsLimits = {
  titleLength: 100,
  descriptionBytes: 5_000,
  tagsLength: 500,
} as const;

export type VideoDetailsField = "title" | "description" | "tags";
export type VideoDetailsProblem = "empty" | "tooLong" | "angleBracket";

const encoder = new TextEncoder();

export function descriptionBytes(description: string) {
  return encoder.encode(description).length;
}

/** YouTube counts the commas between tags, and the quotes around a tag with a space in it. */
export function tagsLength(tags: readonly string[]) {
  return tags.reduce(
    (length, tag) => length + tag.length + (tag.includes(" ") ? 2 : 0),
    Math.max(0, tags.length - 1),
  );
}

/** What YouTube would refuse, by field. Empty when the details can be sent as they are. */
export function videoDetailsProblems(
  details: Pick<VideoDetails, "title" | "description" | "tags">,
): Partial<Record<VideoDetailsField, VideoDetailsProblem>> {
  const problems: Partial<Record<VideoDetailsField, VideoDetailsProblem>> = {};
  if (!details.title.trim()) problems.title = "empty";
  else if (details.title.length > videoDetailsLimits.titleLength) problems.title = "tooLong";
  else if (hasAngleBracket(details.title)) problems.title = "angleBracket";

  if (descriptionBytes(details.description) > videoDetailsLimits.descriptionBytes)
    problems.description = "tooLong";
  else if (hasAngleBracket(details.description)) problems.description = "angleBracket";

  if (tagsLength(details.tags) > videoDetailsLimits.tagsLength) problems.tags = "tooLong";
  else if (details.tags.some(hasAngleBracket)) problems.tags = "angleBracket";
  return problems;
}

/** Splits typed tags at commas and new lines, without empty ones and repeats. */
export function parseTags(text: string): string[] {
  const tags = text
    .split(/[,\n]/)
    .map((tag) => tag.trim())
    .filter(Boolean);
  return [...new Set(tags)];
}

function hasAngleBracket(text: string) {
  return /[<>]/.test(text);
}
