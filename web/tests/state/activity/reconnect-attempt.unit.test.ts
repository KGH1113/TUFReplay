import { describe, expect, test } from "bun:test";
import { needsDataRetry, statusDuringReconnect } from "@/state/activity/reconnect-attempt";

describe("reconnection the user asks for", () => {
  test("shows an offline page as connecting while it runs", () => {
    expect(statusDuringReconnect("error", true)).toBe("connecting");
    expect(statusDuringReconnect("error", false)).toBe("error");
  });

  test("leaves the other states as they are", () => {
    expect(statusDuringReconnect("online", true)).toBe("online");
    expect(statusDuringReconnect("incompatible", true)).toBe("incompatible");
  });

  test("reads the history again only when the game is reachable", () => {
    expect(needsDataRetry({ session: "connected", recorder: "ready" })).toBe(true);
    // Mock mode has no connection events.
    expect(needsDataRetry({ session: null, recorder: null })).toBe(true);
    expect(needsDataRetry({ session: "disconnected", recorder: "unavailable" })).toBe(false);
    expect(needsDataRetry({ session: "reconnecting", recorder: "unavailable" })).toBe(false);
    expect(needsDataRetry({ session: "connected", recorder: "initializing" })).toBe(false);
    expect(needsDataRetry({ session: "connected", recorder: "error" })).toBe(false);
  });
});
