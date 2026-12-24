import { Loading03Icon, Mic01Icon, Tick02Icon, WaveSquareIcon } from "@hugeicons/core-free-icons";
import { HugeiconsIcon } from "@hugeicons/react";
import type { TFunction } from "i18next";
import { DropdownMenu as DropdownMenuPrimitive } from "radix-ui";
import { useTranslation } from "react-i18next";
import { SidebarSettingButton } from "@/components/shell/sidebar-setting-button";
import type { ConnectionStatus } from "@/models/activity/activity-model";
import {
  chosenMicrophone,
  type MicrophoneDevice,
  recordsFromBluetooth,
} from "@/models/microphone/microphone-model";
import { cn } from "@/shared/lib/cn";
import { Switch } from "@/shared/ui/switch";

const SYSTEM_DEFAULT_VALUE = "__tufreplay_system_default__";

export function MicrophoneDeviceMenu({
  connectionStatus,
  devices,
  defaultDeviceBluetooth,
  enabled,
  toggleLocked,
  selectedDeviceId,
  loading,
  pendingDeviceId,
  pendingEnabled,
  error,
  showOffsetCalibration,
  offsetAdjustmentLocked,
  onRefresh,
  onSetEnabled,
  onSelect,
  onAdjustOffset,
}: {
  connectionStatus: ConnectionStatus;
  devices: MicrophoneDevice[];
  defaultDeviceBluetooth: boolean;
  enabled: boolean;
  toggleLocked: boolean;
  selectedDeviceId: string | null;
  loading: boolean;
  pendingDeviceId: string | null | undefined;
  pendingEnabled: boolean | undefined;
  error: string;
  showOffsetCalibration: boolean;
  offsetAdjustmentLocked: boolean;
  onRefresh: () => void;
  onSetEnabled: (enabled: boolean) => void;
  onSelect: (deviceId: string | null) => void;
  onAdjustOffset: () => void;
}) {
  const { t, i18n } = useTranslation("microphone");
  const { t: commonT } = useTranslation("common");
  const locale = i18n.resolvedLanguage ?? "en";
  const connected = connectionStatus === "online";
  const chosen = chosenMicrophone({ devices, selectedDeviceId });
  const disconnected = enabled && chosen?.connected === false;
  const selectedName = chosen ? (chosen.name ?? t("chosenDevice")) : t("systemDefault");
  const selectedValue = chosen?.id ?? SYSTEM_DEFAULT_VALUE;
  const saving = pendingDeviceId !== undefined || pendingEnabled !== undefined;
  const bluetoothInUse =
    enabled && recordsFromBluetooth({ devices, defaultDeviceBluetooth, selectedDeviceId });
  const inputStatus = disconnected ? t("notConnected") : selectedName;
  const warning = disconnected
    ? t("notConnectedWarning")
    : bluetoothInUse
      ? t("bluetoothWarning")
      : null;

  return (
    <DropdownMenuPrimitive.Root onOpenChange={(open) => open && onRefresh()}>
      <DropdownMenuPrimitive.Trigger asChild>
        <SidebarSettingButton
          icon={Mic01Icon}
          label={commonT("settings.microphone")}
          value={
            connected ? (enabled ? inputStatus : t("off")) : commonT("settings.needsConnection")
          }
          attention={connected && (Boolean(warning) || Boolean(error))}
          disabled={!connected}
          aria-label={
            connected
              ? enabled
                ? t("selectCurrent", {
                    name: disconnected ? `${selectedName}, ${inputStatus}` : selectedName,
                  })
                : t("inputOff")
              : t("connectToSelect")
          }
        />
      </DropdownMenuPrimitive.Trigger>
      <DropdownMenuPrimitive.Portal>
        <DropdownMenuPrimitive.Content
          side="right"
          align="end"
          sideOffset={12}
          collisionPadding={12}
          className="z-50 w-[min(20rem,calc(100vw-1.5rem))] origin-[var(--radix-dropdown-menu-content-transform-origin)] rounded-xl border border-border bg-popover p-1.5 text-popover-foreground shadow-xl outline-none data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=closed]:zoom-out-95 data-[state=open]:animate-in data-[state=open]:fade-in-0 data-[state=open]:zoom-in-95 motion-reduce:duration-150 motion-reduce:data-[state=closed]:zoom-out-100 motion-reduce:data-[state=open]:zoom-in-100"
        >
          <div className="flex items-center justify-between gap-3 px-2.5 py-2">
            <div className="min-w-0">
              <p className="text-sm font-semibold">{t("title")}</p>
              <p className="truncate text-xs text-muted-foreground">
                {enabled ? selectedName : t("off")}
              </p>
            </div>
            <div className="flex items-center gap-2">
              {loading || saving ? (
                <HugeiconsIcon
                  aria-label={saving ? t("saving") : t("refreshing")}
                  icon={Loading03Icon}
                  size={15}
                  strokeWidth={2}
                  className="animate-spin text-muted-foreground"
                />
              ) : null}
              <Switch
                checked={enabled}
                disabled={!connected || saving || toggleLocked}
                aria-label={t("enable")}
                onCheckedChange={onSetEnabled}
                onClick={(event) => event.stopPropagation()}
              />
            </div>
          </div>
          {toggleLocked ? (
            <p className="mx-1 mb-1 rounded-md bg-muted/55 px-2 py-1.5 text-xs text-muted-foreground">
              {t("locked")}
            </p>
          ) : null}
          {warning ? (
            <p
              role="status"
              className="mx-1 mb-2 break-keep rounded-md bg-amber-500/12 px-2 py-1.5 text-xs leading-relaxed text-amber-700 dark:text-amber-300"
            >
              {warning}
            </p>
          ) : null}
          {enabled ? (
            <>
              <DropdownMenuPrimitive.Separator className="my-1 h-px bg-border" />
              <DropdownMenuPrimitive.RadioGroup
                value={selectedValue}
                onValueChange={(value) => onSelect(value === SYSTEM_DEFAULT_VALUE ? null : value)}
                className="max-h-72 overflow-y-auto"
              >
                <MicrophoneItem
                  value={SYSTEM_DEFAULT_VALUE}
                  name={t("systemDefault")}
                  description={t("systemDefaultDescription")}
                  disabled={saving}
                />
                {disconnected ? (
                  <MicrophoneItem
                    value={selectedValue}
                    name={selectedName}
                    description={inputStatus}
                    disabled
                    attention
                  />
                ) : null}
                {devices.map((device) => (
                  <MicrophoneItem
                    key={device.id}
                    value={device.id}
                    name={device.name}
                    description={
                      device.bluetooth
                        ? t("bluetoothDevice")
                        : frequencyDescription(device, locale, t("availableDevice"), commonT)
                    }
                    disabled={saving}
                  />
                ))}
              </DropdownMenuPrimitive.RadioGroup>
              {!loading && devices.length === 0 ? (
                <p className="px-2.5 py-2 text-xs text-muted-foreground">{t("noneDetected")}</p>
              ) : null}
            </>
          ) : null}
          {error ? (
            <p
              role="alert"
              className="mx-1 mt-1 rounded-md bg-destructive/10 px-2 py-1.5 text-xs text-destructive"
            >
              {error}
            </p>
          ) : null}
          {enabled && showOffsetCalibration ? (
            <>
              <DropdownMenuPrimitive.Separator className="my-1 h-px bg-border" />
              <DropdownMenuPrimitive.Item
                onSelect={onAdjustOffset}
                disabled={offsetAdjustmentLocked}
                className="flex cursor-default select-none items-center gap-3 rounded-lg px-2.5 py-2 outline-none transition-colors data-[disabled]:pointer-events-none data-[disabled]:opacity-45 data-[highlighted]:bg-muted/70"
              >
                <span className="grid size-8 shrink-0 place-items-center rounded-full bg-primary/15 text-primary">
                  <HugeiconsIcon
                    aria-hidden="true"
                    icon={WaveSquareIcon}
                    size={16}
                    strokeWidth={2}
                  />
                </span>
                <span className="min-w-0">
                  <span className="block text-sm font-medium">{t("adjustOffset")}</span>
                  <span className="block truncate text-xs text-muted-foreground">
                    {offsetAdjustmentLocked ? t("timingLocked") : t("alignAudio")}
                  </span>
                </span>
              </DropdownMenuPrimitive.Item>
            </>
          ) : null}
        </DropdownMenuPrimitive.Content>
      </DropdownMenuPrimitive.Portal>
    </DropdownMenuPrimitive.Root>
  );
}

function MicrophoneItem({
  value,
  name,
  description,
  disabled,
  attention = false,
}: {
  value: string;
  name: string;
  description: string;
  disabled: boolean;
  /** Stays readable though it can't be picked. */
  attention?: boolean;
}) {
  return (
    <DropdownMenuPrimitive.RadioItem
      value={value}
      disabled={disabled}
      onSelect={(event) => event.preventDefault()}
      className={cn(
        "relative flex cursor-default select-none items-center rounded-lg py-2 pl-2.5 pr-9 outline-none transition-colors data-[disabled]:pointer-events-none data-[highlighted]:bg-muted/70",
        !attention && "data-[disabled]:opacity-50",
      )}
    >
      <div className="min-w-0">
        <p className="truncate text-sm font-medium">{name}</p>
        <p className={cn("truncate text-xs", attention ? "text-warning" : "text-muted-foreground")}>
          {description}
        </p>
      </div>
      <DropdownMenuPrimitive.ItemIndicator className="absolute right-2.5 grid size-5 place-items-center rounded-full bg-primary/15 text-primary">
        <HugeiconsIcon aria-hidden="true" icon={Tick02Icon} size={13} strokeWidth={2.4} />
      </DropdownMenuPrimitive.ItemIndicator>
    </DropdownMenuPrimitive.RadioItem>
  );
}

function frequencyDescription(
  device: MicrophoneDevice,
  locale: string,
  availableLabel: string,
  commonT: TFunction<"common">,
) {
  if (device.minFrequency <= 0 || device.maxFrequency <= 0) return availableLabel;
  if (device.minFrequency === device.maxFrequency)
    return commonT("units.hertz", { value: device.maxFrequency.toLocaleString(locale) });
  return commonT("units.hertz", {
    value: `${device.minFrequency.toLocaleString(locale)}–${device.maxFrequency.toLocaleString(locale)}`,
  });
}
