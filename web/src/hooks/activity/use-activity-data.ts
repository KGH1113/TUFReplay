import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useCallback, useEffect, useRef, useState } from "react";
import { useApiPromise, useMockEnabled } from "@/api/app-api-provider";
import type { AppSession, ConnectionStatus } from "@/models/activity/activity-model";
import { diagnosticErrorMessage } from "@/models/activity/localized-error";
import type { Health } from "@/models/health/health-model";
import { ApiError } from "@/shared/errors/api-error";
import { IpcProtocolMismatchError } from "@/shared/errors/ipc-protocol-mismatch-error";
import {
  activityQueryKeys,
  adjustLockedRunCounts,
  mergeRecentAppSessions,
  RECENT_ACTIVITY_SESSION_LIMIT,
  refreshesOnActivityChange,
} from "@/state/activity/activity-queries";
import {
  type ActivityConnectionSnapshot,
  observeActivityConnection,
} from "@/state/activity/connection-lifecycle";
import {
  needsDataRetry,
  RECONNECT_ATTEMPT_MS,
  statusDuringReconnect,
} from "@/state/activity/reconnect-attempt";

interface ActivityDataSnapshot {
  sessions: AppSession[];
  health: Health;
}

export function useActivityData() {
  const apiPromise = useApiPromise();
  const mockEnabled = useMockEnabled();
  const queryClient = useQueryClient();
  const [connectionState, setConnectionState] = useState<ActivityConnectionSnapshot>({
    session: null,
    recorder: null,
  });
  useEffect(() => {
    let disposed = false;
    let cleanup = () => {};
    void apiPromise
      .then((api) => {
        if (disposed) return;
        const activity = api.events.on("activity.changed", () => {
          void queryClient.invalidateQueries({
            queryKey: activityQueryKeys.all,
            predicate: (query) => refreshesOnActivityChange(query.queryKey),
          });
        });
        const connection = observeActivityConnection(api.events, setConnectionState, () => {
          void queryClient.invalidateQueries({}, { cancelRefetch: false });
        });
        cleanup = () => {
          activity();
          connection();
        };
      })
      .catch(() => {});
    return () => {
      disposed = true;
      cleanup();
    };
  }, [apiPromise, queryClient]);
  const query = useQuery({
    queryKey: activityQueryKeys.sessions,
    retry: (failureCount, error) =>
      failureCount < 2 && error instanceof ApiError && error.kind === "connection",
    retryDelay: (attempt) => Math.min(5_000, 500 * 2 ** attempt),
    queryFn: async () => {
      const api = await apiPromise;
      const health = await api.health.get();
      const current = queryClient.getQueryData<ActivityDataSnapshot>(
        activityQueryKeys.sessions,
      )?.sessions;
      if (current) {
        const recent = await api.activity.listAppSessions(0, RECENT_ACTIVITY_SESSION_LIMIT);
        return { sessions: mergeRecentAppSessions(current, recent), health };
      }
      const sessions = await api.activity.listAllAppSessions((items) => {
        queryClient.setQueryData<ActivityDataSnapshot>(activityQueryKeys.sessions, {
          sessions: items,
          health,
        });
      });
      return { sessions, health };
    },
  });

  // A day delete can remove sessions older than the recent page the refresh rereads.
  const reloadAllSessions = useCallback(async () => {
    const api = await apiPromise;
    const [health, sessions] = await Promise.all([
      api.health.get(),
      api.activity.listAllAppSessions(),
    ]);
    await queryClient.cancelQueries({ queryKey: activityQueryKeys.sessions, exact: true });
    queryClient.setQueryData<ActivityDataSnapshot>(activityQueryKeys.sessions, {
      sessions,
      health,
    });
  }, [apiPromise, queryClient]);
  const adjustLockedRuns = useCallback(
    (levelSessionId: string, lockedDelta: number, lockedClearDelta: number) => {
      queryClient.setQueryData<ActivityDataSnapshot>(activityQueryKeys.sessions, (current) =>
        current
          ? {
              ...current,
              sessions: adjustLockedRunCounts(
                current.sessions,
                levelSessionId,
                lockedDelta,
                lockedClearDelta,
              ),
            }
          : current,
      );
    },
    [queryClient],
  );

  const connectionStatus =
    connectionState.session === "incompatible"
      ? "incompatible"
      : connectionState.session === "disconnected" || connectionState.session === "closed"
        ? "error"
        : connectionState.recorder === "error"
          ? "error"
          : connectionState.session === "reconnecting" ||
              connectionState.recorder === "unavailable" ||
              connectionState.recorder === "initializing"
            ? "connecting"
            : statusForQuery(query.status, query.error);
  const reconnection = useReconnection(connectionStatus, () => {
    void apiPromise.then((api) => {
      api.connection?.check();
      if (needsDataRetry(connectionState)) void query.refetch({ cancelRefetch: false });
    });
  });
  const status = statusDuringReconnect(connectionStatus, reconnection.attempting);
  return {
    sessions: query.data?.sessions ?? [],
    health: status === "online" && query.status === "success" ? query.data.health : null,
    status,
    error: diagnosticErrorMessage(query.error),
    versionMismatch: query.error instanceof IpcProtocolMismatchError ? query.error.direction : null,
    retry: query.refetch,
    reconnect: reconnection.reconnect,
    reconnecting: reconnection.attempting,
    reloadAllSessions,
    adjustLockedRuns,
    mockEnabled,
  };
}

interface ReconnectAttempt {
  promise: Promise<boolean>;
  finish: (connected: boolean) => void;
}

/**
 * Runs the reconnection the user asked for: looks for the game at once and shows it as connecting
 * for a moment. Resolves true once the game answers, or false when it still cannot be reached.
 * Asking again while an attempt runs joins it, so repeated presses send nothing more.
 */
function useReconnection(status: ConnectionStatus, start: () => void) {
  const [attempting, setAttempting] = useState(false);
  const attempt = useRef<ReconnectAttempt | null>(null);
  const latestStatus = useRef(status);
  latestStatus.current = status;
  const latestStart = useRef(start);
  latestStart.current = start;

  useEffect(() => {
    if (status === "online") attempt.current?.finish(true);
  }, [status]);
  useEffect(() => () => attempt.current?.finish(false), []);

  const reconnect = useCallback((): Promise<boolean> => {
    if (attempt.current) return attempt.current.promise;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let resolve!: (connected: boolean) => void;
    const promise = new Promise<boolean>((done) => {
      resolve = done;
    });
    const current: ReconnectAttempt = {
      promise,
      finish(connected) {
        if (attempt.current !== current) return;
        clearTimeout(timer);
        attempt.current = null;
        setAttempting(false);
        resolve(connected);
      },
    };
    attempt.current = current;
    setAttempting(true);
    // Still connecting at the end means the game answered and its recorder is starting.
    timer = setTimeout(
      () => current.finish(latestStatus.current !== "error"),
      RECONNECT_ATTEMPT_MS,
    );
    latestStart.current();
    return promise;
  }, []);

  return { attempting, reconnect };
}

function statusForQuery(status: "pending" | "error" | "success", cause: unknown): ConnectionStatus {
  if (status === "pending") return "connecting";
  if (status === "success") return "online";
  return connectionStatusForError(cause);
}

export function connectionStatusForError(cause: unknown): ConnectionStatus {
  return cause instanceof IpcProtocolMismatchError ||
    (cause instanceof ApiError && cause.kind === "protocol")
    ? "incompatible"
    : "error";
}
