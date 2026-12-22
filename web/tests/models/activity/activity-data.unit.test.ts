import { describe, expect, test } from "bun:test";
import {
  aggregateRunMarkers,
  groupSessionsByDay,
  isClearRun,
  levelCardsOfDays,
  summarizeLevelRuns,
} from "@/models/activity/activity-data";
import type { ActivityRun, AppSession, LevelSession } from "@/models/activity/activity-model";
import { dayDeleteBlocker, summarizeDayDeletion } from "@/models/activity/day-deletion";
import { runEndPercent, tileProgressPercent } from "@/models/activity/run-progress";
import { adjustLockedRunCounts } from "@/state/activity/activity-queries";

const session = (id: string, started: string): AppSession => ({
  id: id,
  startedAtUtc: started,
  endedAtUtc: null,
  recorderTimeZoneId: "Asia/Seoul",
  recorderUtcOffsetMinutes: 540,
  levelSessions: [],
});
const visit = (
  id: string,
  logicalLevelId: string,
  appSessionId: string,
  openedAtUtc: string,
  runCount: number,
  levelGroupId = "group-7",
  clearRunCount = 0,
  noFailRunCount = 0,
  lockedRunCount = 0,
  lockedClearRunCount = 0,
): LevelSession => ({
  id: id,
  logicalLevelId: logicalLevelId,
  levelGroupId: levelGroupId,
  appSessionId: appSessionId,
  tufLevelId: 7,
  relativeLevelPath: "song.adofai",
  song: "Same level",
  author: "Creator",
  artist: "artist",
  openedAtUtc: openedAtUtc,
  closedAtUtc: null,
  floorCount: 100,
  runCount: runCount,
  clearRunCount: clearRunCount,
  noFailRunCount: noFailRunCount,
  firstStartTile: 0,
  lastStartTile: 0,
  chartAvailable: true,
  lockedRunCount: lockedRunCount,
  lockedClearRunCount: lockedClearRunCount,
});
const run = (id: string, start: number, last: number, result = "failed"): ActivityRun => ({
  id: id,
  levelSessionId: "l",
  tufLevelId: 1,
  runIndex: 1,
  startedAtUtc: "2026-01-01T00:00:00Z",
  endedAtUtc: null,
  startTile: start,
  lastTile: last,
  result: result,
  noFailMode: false,
  gameplayStartSongPosition: null,
  levelPitchPercent: 100,
  effectivePitch: 1,
  xAccuracy: 0.95,
  judgmentDifficulty: "Strict",
  judgmentSystem: "Legacy",
  judgmentCounts: {
    Overload: 0,
    TooEarly: 0,
    Early: 0,
    EarlyPerfect: 0,
    Perfect: 0,
    PerfectMinus: 0,
    XPerfect: 0,
    PerfectPlus: 0,
    LatePerfect: 0,
    Late: 0,
    TooLate: 0,
    Miss: 0,
  },
  inputCount: 0,
  hitContextCount: 0,
  floorCount: 100,
  inputBytes: 0,
  hitContextBytes: 0,
  hasMicrophoneRecording: false,
  microphoneRecordingBytes: 0,
  microphoneDurationSeconds: null,
  microphoneSampleRate: null,
  microphoneChannels: null,
  microphoneRecordingPermanent: false,
  microphoneRecordingExpiresAtUtc: null,
  hasCameraRecording: false,
  cameraRecordingBytes: 0,
  cameraRecordingPermanent: false,
  cameraRecordingExpiresAtUtc: null,
  replayPlayable: true,
  replayUnavailableReason: null,
  locked: false,
  hasRenderedVideo: false,
  youTubeVideo: null,
});

describe("activity data", () => {
  test("groups every nested session under the app-session start day in the selected timezone", () => {
    const sessions = [
      session("late", "2026-01-01T23:30:00Z"),
      session("early", "2026-01-01T01:00:00Z"),
    ];
    expect(
      groupSessionsByDay(sessions, "Asia/Seoul").map((day) => [
        day.date,
        day.appSessions.map((item) => item.id),
      ]),
    ).toEqual([
      ["2026-01-02", ["late"]],
      ["2026-01-01", ["early"]],
    ]);
  });

  test("aggregates markers by startTile with the exact marker fields", () => {
    expect(aggregateRunMarkers([run("a", 12, 20), run("b", 12, 30, "cleared")])).toEqual([
      { id: "floor-12", floorIndex: 12, count: 2, clearCount: 0, bestLastFloorIndex: 30 },
    ]);
  });

  test("rounds progress down so only a run that reached the end shows 100%", () => {
    // A real fail: tile 4880 of 4896 is 99.67%, which rounding used to show as 100%.
    const nearEnd = { ...run("near-end", 0, 4880, "failed"), floorCount: 4896 };
    expect(runEndPercent(nearEnd)).toBe(99);
    expect(summarizeLevelRuns([nearEnd]).bestFromStartPercent).toBe(99);
    expect(tileProgressPercent(4896, 4896)).toBe(100);
    expect(tileProgressPercent(29, 100)).toBe(29);
    expect(tileProgressPercent(5000, 4896)).toBe(100);
    expect(tileProgressPercent(-1, 4896)).toBe(0);
  });

  test("counts a full run from tile zero at the level's speed, including No-Fail runs without a death", () => {
    const qualified = run("qualified", 0, 100, "cleared");
    const checkpoint = run("checkpoint", 40, 100, "cleared");
    const noFail = { ...run("no-fail", 0, 100, "completed"), noFailMode: true };
    const roundedOnly = run("rounded", 0, 99, "failed");
    const noFailMiss = run("no-fail-miss", 0, 100, "completed");
    const noFailOverload = run("no-fail-overload", 0, 100, "completed");

    expect([qualified, checkpoint, noFail, roundedOnly].map(isClearRun)).toEqual([
      true,
      false,
      true,
      false,
    ]);
    expect(
      isClearRun({
        ...noFailMiss,
        noFailMode: true,
        judgmentCounts: { ...noFailMiss.judgmentCounts, Miss: 1 },
      }),
    ).toBe(false);
    expect(
      isClearRun({
        ...noFailOverload,
        noFailMode: true,
        judgmentCounts: { ...noFailOverload.judgmentCounts, Overload: 1 },
      }),
    ).toBe(false);
    expect(
      [
        { ...qualified, effectivePitch: 0.75 },
        { ...qualified, levelPitchPercent: 90, effectivePitch: Math.fround(0.9) },
        { ...qualified, effectivePitch: 1.2 },
        { ...qualified, levelPitchPercent: null, effectivePitch: null },
      ].map(isClearRun),
    ).toEqual([false, true, true, true]);
    expect(aggregateRunMarkers([qualified, checkpoint, noFail, roundedOnly])).toEqual([
      { id: "floor-0", floorIndex: 0, count: 3, clearCount: 2, bestLastFloorIndex: 100 },
      { id: "floor-40", floorIndex: 40, count: 1, clearCount: 0, bestLastFloorIndex: 100 },
    ]);
  });

  test("deduplicates the same logical level while preserving visits across app sessions", () => {
    const first = session("app-a", "2026-01-01T01:00:00Z");
    const second = session("app-b", "2026-01-01T02:00:00Z");
    first.levelSessions = [visit("visit-a", "logical-7", first.id, first.startedAtUtc, 2)];
    second.levelSessions = [visit("visit-b", "logical-7", second.id, second.startedAtUtc, 3)];
    const [day] = groupSessionsByDay([first, second], "UTC");
    expect(day.levelSessions).toHaveLength(1);
    expect(day.levelSessions[0]).toMatchObject({
      id: "logical-7",
      visitCount: 2,
      runCount: 5,
      hiddenRunCount: 0,
    });
    expect(day.runCount).toBe(5);
  });

  test("orders level cards by their latest opening time, not their closing time", () => {
    const first = session("app-first", "2026-01-01T09:00:00Z");
    const second = session("app-second", "2026-01-01T10:00:00Z");
    first.levelSessions = [
      visit("b-first", "logical-b", first.id, "2026-01-01T09:10:00Z", 1, "group-b"),
      visit("a-first", "logical-a", first.id, "2026-01-01T09:20:00Z", 1, "group-a"),
    ];
    const bLast = visit("b-last", "logical-b", second.id, "2026-01-01T10:00:00Z", 1, "group-b");
    bLast.closedAtUtc = "2026-01-01T11:00:00Z";
    second.levelSessions = [
      bLast,
      visit("a-last", "logical-a", second.id, "2026-01-01T10:30:00Z", 1, "group-a"),
    ];

    const [day] = groupSessionsByDay([first, second], "UTC");
    expect(day.levelSessions.map((level) => level.levelGroupId)).toEqual(["group-a", "group-b"]);
  });

  test("keeps different chart files under the same TUF ID on separate cards", () => {
    const app = session("app", "2026-01-01T01:00:00Z");
    const first = visit("first", "first-level", app.id, app.startedAtUtc, 2, "first-file");
    const second = visit("second", "second-level", app.id, app.startedAtUtc, 3, "second-file");
    second.relativeLevelPath = "EX/Merry Christmas EX.adofai";
    app.levelSessions = [first, second];

    const [day] = groupSessionsByDay([app], "UTC");
    expect(day.levelSessions).toHaveLength(2);
    expect(day.levelSessions.map((level) => level.relativeLevelPath)).toEqual([
      "song.adofai",
      "EX/Merry Christmas EX.adofai",
    ]);
    expect(day.runCount).toBe(5);
  });

  test("shows only the latest revision and counts runs from earlier revisions as hidden", () => {
    const before = session("app-before", "2026-01-01T01:00:00Z");
    const after = session("app-after", "2026-01-01T02:00:00Z");
    before.levelSessions = [
      visit("visit-before", "revision-before", before.id, before.startedAtUtc, 3, "group-7", 2, 1),
    ];
    after.levelSessions = [
      visit("visit-after", "revision-after", after.id, after.startedAtUtc, 5, "group-7", 4, 2),
    ];

    const [day] = groupSessionsByDay([before, after], "UTC");
    expect(day.levelSessions).toHaveLength(1);
    expect(day.levelSessions[0]).toMatchObject({
      id: "revision-after",
      runCount: 5,
      clearRunCount: 4,
      noFailRunCount: 2,
      hiddenRunCount: 3,
    });
    expect(day.runCount).toBe(5);
    expect(day.clearRunCount).toBe(4);
  });

  test("keeps an earlier day's counts but blocks its outdated revision", () => {
    const oldDay = session("app-old", "2026-08-14T01:00:00Z");
    const beforeEdit = session("app-before-edit", "2026-08-16T01:00:00Z");
    const afterEdit = session("app-after-edit", "2026-08-16T02:00:00Z");
    oldDay.levelSessions = [
      visit("visit-old", "revision-a", oldDay.id, oldDay.startedAtUtc, 4, "group-7", 2),
    ];
    beforeEdit.levelSessions = [
      visit(
        "visit-before-edit",
        "revision-a",
        beforeEdit.id,
        beforeEdit.startedAtUtc,
        3,
        "group-7",
        1,
      ),
    ];
    afterEdit.levelSessions = [
      visit(
        "visit-after-edit",
        "revision-b",
        afterEdit.id,
        afterEdit.startedAtUtc,
        5,
        "group-7",
        4,
      ),
    ];

    const [latestDay, earlierDay] = groupSessionsByDay([oldDay, beforeEdit, afterEdit], "UTC");
    expect(latestDay.levelSessions[0]).toMatchObject({
      id: "revision-b",
      canOpen: true,
      runCount: 5,
      visibleRunCount: 5,
      hiddenRunCount: 3,
    });
    expect(latestDay.runCount).toBe(5);
    expect(earlierDay.levelSessions[0]).toMatchObject({
      id: "revision-a",
      canOpen: false,
      runCount: 4,
      visibleRunCount: 0,
      hiddenRunCount: 4,
    });
    expect(earlierDay).toMatchObject({ hasOpenableLevels: false, runCount: 4, clearRunCount: 2 });
  });

  test("uses every visit of the revision played most recently after an A-B-A sequence", () => {
    const firstA = session("app-a1", "2026-01-01T01:00:00Z");
    const revisionB = session("app-b", "2026-01-01T02:00:00Z");
    const latestA = session("app-a2", "2026-01-01T03:00:00Z");
    firstA.levelSessions = [visit("visit-a1", "revision-a", firstA.id, firstA.startedAtUtc, 2)];
    revisionB.levelSessions = [
      visit("visit-b", "revision-b", revisionB.id, revisionB.startedAtUtc, 4),
    ];
    latestA.levelSessions = [visit("visit-a2", "revision-a", latestA.id, latestA.startedAtUtc, 3)];

    const [day] = groupSessionsByDay([firstA, revisionB, latestA], "UTC");
    expect(day.levelSessions[0]).toMatchObject({
      id: "revision-a",
      visitCount: 2,
      runCount: 5,
      hiddenRunCount: 4,
    });
  });

  test("keeps the same logical level's summary scoped to each day", () => {
    const first = session("app-a", "2026-01-01T01:00:00Z");
    const second = session("app-b", "2026-01-02T01:00:00Z");
    first.levelSessions = [visit("visit-a", "logical-7", first.id, first.startedAtUtc, 2)];
    second.levelSessions = [visit("visit-b", "logical-7", second.id, second.startedAtUtc, 5)];

    const days = groupSessionsByDay([first, second], "UTC");
    expect(days.map((day) => [day.date, day.levelSessions[0].runCount])).toEqual([
      ["2026-01-02", 5],
      ["2026-01-01", 2],
    ]);
    expect(days.map((day) => day.levelSessions[0].hiddenRunCount)).toEqual([0, 0]);
  });

  test("lists the level cards of every open day, not only the selected one", () => {
    const first = session("app-a", "2026-01-01T01:00:00Z");
    const second = session("app-b", "2026-01-02T01:00:00Z");
    const third = session("app-c", "2026-01-03T01:00:00Z");
    first.levelSessions = [visit("visit-a", "logical-1", first.id, first.startedAtUtc, 2)];
    second.levelSessions = [visit("visit-b", "logical-2", second.id, second.startedAtUtc, 3)];
    third.levelSessions = [visit("visit-c", "logical-3", third.id, third.startedAtUtc, 4)];
    const days = groupSessionsByDay([first, second, third], "UTC");

    expect(
      levelCardsOfDays(days, new Set(["2026-01-01", "2026-01-03"])).map((level) => level.id),
    ).toEqual(["logical-3", "logical-1"]);
    expect(levelCardsOfDays(days, new Set())).toEqual([]);
  });

  test("counts locked runs across every visit of the day, including hidden revisions", () => {
    const before = session("app-before", "2026-01-01T01:00:00Z");
    const after = session("app-after", "2026-01-01T02:00:00Z");
    before.levelSessions = [
      visit(
        "visit-before",
        "revision-before",
        before.id,
        before.startedAtUtc,
        3,
        "group-7",
        1,
        0,
        1,
      ),
    ];
    after.levelSessions = [
      visit(
        "visit-after",
        "revision-after",
        after.id,
        after.startedAtUtc,
        5,
        "group-7",
        2,
        0,
        2,
        1,
      ),
    ];

    const [day] = groupSessionsByDay([before, after], "UTC");
    expect(day.lockedRunCount).toBe(3);
  });
});

describe("day deletion", () => {
  const dayWith = (...visits: LevelSession[]) => {
    const app = session("app", "2026-01-01T01:00:00Z");
    app.levelSessions = visits;
    return groupSessionsByDay([app], "UTC")[0];
  };

  test("deletes every unlocked run and keeps clears only when asked", () => {
    const day = dayWith(
      visit("a", "level-a", "app", "2026-01-01T01:00:00Z", 10, "group-a", 3, 0, 2, 1),
      visit("b", "level-b", "app", "2026-01-01T01:10:00Z", 4, "group-b", 1),
    );

    expect(summarizeDayDeletion(day, true)).toMatchObject({
      totalRunCount: 14,
      lockedRunCount: 2,
      unlockedClearRunCount: 3,
      keepRunCount: 5,
      deleteRunCount: 9,
    });
    expect(summarizeDayDeletion(day, false)).toMatchObject({ keepRunCount: 2, deleteRunCount: 12 });
  });

  test("counts runs from older revisions that the level list hides", () => {
    const app = session("app", "2026-01-01T01:00:00Z");
    app.levelSessions = [
      visit("old", "revision-old", "app", "2026-01-01T01:00:00Z", 3),
      visit("new", "revision-new", "app", "2026-01-01T02:00:00Z", 5),
    ];
    const [day] = groupSessionsByDay([app], "UTC");

    expect(summarizeDayDeletion(day, false)).toMatchObject({
      totalRunCount: 8,
      hiddenRunCount: 3,
      deleteRunCount: 8,
    });
  });

  test("explains why a day cannot be deleted", () => {
    expect(
      dayDeleteBlocker(dayWith(visit("a", "l", "app", "2026-01-01T01:00:00Z", 2, "g", 0, 0, 2))),
    ).toBe("all_locked");
    expect(dayDeleteBlocker(dayWith(visit("a", "l", "app", "2026-01-01T01:00:00Z", 0)))).toBe(
      "empty",
    );
    expect(
      dayDeleteBlocker(dayWith(visit("a", "l", "app", "2026-01-01T01:00:00Z", 2, "g", 0, 0, 1))),
    ).toBe(null);
  });

  test("patches the cached lock counts of one level session", () => {
    const app = session("app", "2026-01-01T01:00:00Z");
    app.levelSessions = [
      visit("a", "level-a", "app", "2026-01-01T01:00:00Z", 4, "group-a", 2, 0, 1, 0),
      visit("b", "level-b", "app", "2026-01-01T01:10:00Z", 4),
    ];

    const [locked] = adjustLockedRunCounts([app], "a", 1, 1);
    expect(locked.levelSessions[0]).toMatchObject({ lockedRunCount: 2, lockedClearRunCount: 1 });
    expect(locked.levelSessions[1]).toBe(app.levelSessions[1]);
    const [unlocked] = adjustLockedRunCounts([app], "b", -1, 0);
    expect(unlocked.levelSessions[1]).toMatchObject({ lockedRunCount: 0 });
  });
});
