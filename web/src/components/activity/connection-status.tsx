import { Loading03Icon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import type { ComponentProps } from "react";
import { useTranslation } from "react-i18next";
import type { ConnectionStatus } from "@/models/activity/activity-model";
import { cn } from "@/shared/lib/cn";
import { Button } from "@/shared/ui/button";

/** One plain line under the app name saying whether ADOFAI is reachable. */
export function ConnectionStatusText({
  status,
  mockEnabled,
}: {
  status: ConnectionStatus;
  mockEnabled: boolean;
}) {
  const { t } = useTranslation("common");
  const problem = status === "error" || status === "incompatible";
  return (
    <p
      role="status"
      className={cn(
        "truncate text-xs leading-tight",
        problem ? "text-warning" : "text-muted-foreground",
      )}
    >
      {mockEnabled
        ? t("connection.demo")
        : t(
            status === "online"
              ? "connection.connected"
              : status === "connecting"
                ? "connection.connecting"
                : status === "incompatible"
                  ? "connection.updateRequired"
                  : "connection.disconnected",
          )}
    </p>
  );
}

/** Retry sits next to the status while the connection has failed and while its retry runs. */
export function ConnectionRetryButton({
  status,
  reconnecting,
  onRetry,
}: {
  status: ConnectionStatus;
  reconnecting: boolean;
  onRetry: () => void;
}) {
  const { t } = useTranslation("common");
  if (!reconnecting && status !== "error" && status !== "incompatible") return null;
  return (
    <ReconnectButton
      label={t("actions.retry")}
      pending={reconnecting}
      onPress={onRetry}
      size="xs"
      variant="secondary"
      className="shrink-0"
    />
  );
}

/**
 * A button that starts a reconnection. While it runs, a spinner takes the label's place and the
 * button keeps its size, so nothing around it moves.
 */
export function ReconnectButton({
  label,
  pending,
  onPress,
  size,
  variant,
  className,
}: {
  label: string;
  pending: boolean;
  onPress: () => void;
} & Pick<ComponentProps<typeof Button>, "size" | "variant" | "className">) {
  const { t } = useTranslation("common");
  return (
    <Button
      size={size}
      variant={variant}
      onClick={onPress}
      disabled={pending}
      aria-busy={pending || undefined}
      className={cn("relative", className)}
    >
      <span className={pending ? "invisible" : undefined}>{label}</span>
      {pending ? (
        <span className="absolute inset-0 grid place-items-center">
          <HugeiconsIcon
            aria-hidden="true"
            icon={Loading03Icon}
            size={14}
            strokeWidth={2}
            className="animate-spin motion-reduce:animate-none"
          />
          <span className="sr-only">{t("connection.connecting")}</span>
        </span>
      ) : null}
    </Button>
  );
}
