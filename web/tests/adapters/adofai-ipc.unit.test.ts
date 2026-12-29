import { describe, expect, test } from "bun:test";
import { createIpc } from "adofai-ipc";
import { createLazyAppChannels, createRecorderSnapshots } from "@/adapters/adofai-ipc/connection";
import { scriptedChannels } from "../fixtures/local-message-peer";

describe("typed ADOFAI recorder adapter", () => {
  test("the installed SDK joins an active scan and wakes the next retry", async () => {
    let scans = 0;
    let available = false;
    const app = createIpc({
      startPort: 32145,
      endPort: 32145,
      transportFactory: () => {
        let receive = (_text: string) => {};
        return {
          async connect() {
            scans++;
            if (!available) throw new Error("Game closed");
            receive(
              JSON.stringify({
                id: "welcome",
                kind: "welcome",
                name: "connection.welcome",
                payload: {
                  server: "AdofaiIpc",
                  protocolVersion: 3,
                  peerId: "peer",
                  connectionId: "connection",
                },
              }),
            );
          },
          onMessage(listener) {
            receive = listener;
            return () => {};
          },
          onClose: () => () => {},
          send() {},
          close() {},
        };
      },
    }).registerApp({ displayName: "Test" });
    try {
      expect(await Promise.all([app.reconnect(), app.reconnect()])).toEqual([false, false]);
      expect(scans).toBe(1);
      available = true;
      expect(await app.reconnect()).toBe(true);
      expect(scans).toBe(2);
    } finally {
      app.dispose();
    }
  });

  test("retains initial snapshots for late subscribers and clears disconnected state", () => {
    const snapshots = createRecorderSnapshots();
    snapshots.handlers.activityChanged({ value: { revision: 3, runId: null } });
    const first: unknown[] = [];
    snapshots.on("activityChanged", (value) => first.push(value))();
    expect(first).toEqual([{ revision: 3, runId: null }]);
    snapshots.clear();
    const stale: unknown[] = [];
    snapshots.on("activityChanged", (value) => stale.push(value))();
    expect(stale).toEqual([]);
    snapshots.handlers.activityChanged({ value: { revision: 4, runId: "new-session" } });
    snapshots.on("activityChanged", (value) => stale.push(value))();
    expect(stale).toEqual([{ revision: 4, runId: "new-session" }]);
  });
  test("retains a terminal render snapshot independently from other jobs", () => {
    const snapshots = createRecorderSnapshots();
    const base = {
      runId: "run",
      progress: 1,
      stage: null,
      outputFile: null,
      warnings: [],
      waitingForGameFocus: false,
      errorCode: null,
      errorMessage: null,
      errorDetails: null,
    };
    snapshots.handlers.renderStateChanged({
      value: { ...base, jobId: "owned", state: "completed" },
    });
    snapshots.handlers.renderStateChanged({
      value: { ...base, jobId: "other", state: "preparing" },
    });
    const ids: string[] = [];
    snapshots.on("renderStateChanged", (value) => ids.push(value.jobId))();
    expect(ids).toEqual(["owned", "other"]);
  });
  test("a failed initial connection can be retried through the same ports", async () => {
    let attempts = 0;
    const channels = createLazyAppChannels(async () => {
      if (++attempts === 1) throw new Error("Start the game.");
      return scriptedChannels(() => ({}));
    });
    await expect(channels.recorder.whenReady()).rejects.toThrow("Start the game.");
    await channels.recorder.whenReady();
    expect(attempts).toBe(2);
  });
  test("manual reconnect loads once and forwards each scan result", async () => {
    let attempts = 0;
    let checks = 0;
    const channels = createLazyAppChannels(async () => {
      attempts++;
      return {
        ...scriptedChannels(() => ({})),
        session: {
          state: "connected",
          onState: () => () => {},
          reconnect: async () => {
            return ++checks > 1;
          },
        },
      };
    });
    expect(await channels.session?.reconnect?.()).toBe(false);
    expect(await channels.session?.reconnect?.()).toBe(true);
    expect(attempts).toBe(1);
    expect(checks).toBe(2);
  });
});
