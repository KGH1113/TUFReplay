import type { ConnectionStatus } from "@/models/activity/activity-model";
import type { ActivityConnectionSnapshot } from "@/state/activity/connection-lifecycle";

/** While the user's reconnection runs, the offline page says it is connecting. */
export function statusDuringReconnect(
  status: ConnectionStatus,
  attempting: boolean,
): ConnectionStatus {
  return attempting && status === "error" ? "connecting" : status;
}

/**
 * Whether the game is reachable and only a request failed, so reading the history again is the
 * retry. While the connection is down, a read would only wait for it; the connection lifecycle
 * reads again once the recorder is ready.
 */
export function needsDataRetry(connection: ActivityConnectionSnapshot): boolean {
  const { session, recorder } = connection;
  return (
    (session === null && recorder === null) || (session === "connected" && recorder === "ready")
  );
}
