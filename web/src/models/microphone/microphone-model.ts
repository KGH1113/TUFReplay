import type {
  MicrophoneDevicesStateDto,
  MicrophoneTimingSettingsDto,
} from "@/schemas/microphone/microphone-schema";

export type MicrophoneDevice = ReturnType<typeof mapMicrophoneDevice>;
export type MicrophoneDevicesState = ReturnType<typeof mapMicrophoneDevicesState>;
export type MicrophoneTimingSettings = ReturnType<typeof mapMicrophoneTimingSettings>;

export function mapMicrophoneDevice(dto: MicrophoneDevicesStateDto["Devices"][number]) {
  return {
    id: dto.Id,
    name: dto.Name,
    minFrequency: dto.MinFrequency,
    maxFrequency: dto.MaxFrequency,
    bluetooth: dto.Bluetooth,
  };
}

export function mapMicrophoneDevicesState(dto: MicrophoneDevicesStateDto) {
  return {
    enabled: dto.Enabled,
    toggleLocked: dto.ToggleLocked,
    devices: dto.Devices.map(mapMicrophoneDevice),
    defaultDeviceBluetooth: dto.DefaultDeviceBluetooth,
    selectedDeviceId: dto.SelectedDeviceId,
    microphoneOffsetMs: dto.MicrophoneOffsetMs,
  };
}

export function mapMicrophoneTimingSettings(dto: MicrophoneTimingSettingsDto) {
  return {
    microphoneOffsetMs: dto.MicrophoneOffsetMs,
  };
}

/** The microphone the player chose, or null for the system default. */
export function chosenMicrophone({
  devices,
  selectedDeviceId: id,
}: {
  devices: MicrophoneDevice[];
  selectedDeviceId: string | null;
}): { id: string; name: string | null; connected: boolean } | null {
  if (id === null) return null;
  // Settings from older versions hold the device's name, which the recorder accepts if it is unique.
  const named = devices.filter((device) => device.name === id);
  const device =
    devices.find((device) => device.id === id) ?? (named.length === 1 ? named[0] : null);
  return device
    ? { id: device.id, name: device.name, connected: true }
    : { id, name: nameFromId(id, devices), connected: false };
}

/**
 * A device that is not connected leaves only its saved ID to name it by. On Windows and Linux that
 * is the name itself. macOS puts the name into a USB device's ID and uses codes for the others.
 */
function nameFromId(id: string, devices: MicrophoneDevice[]) {
  const [engine, , usbName] = id.split(":");
  if (engine === "AppleUSBAudioEngine") return usbName || null;
  const namesAreIds = devices.length > 0 && devices.every((device) => device.id === device.name);
  return namesAreIds ? id : null;
}

/** A Bluetooth headset microphone switches the headset to its lower-quality call mode. */
export function recordsFromBluetooth(state: {
  devices: MicrophoneDevice[];
  defaultDeviceBluetooth: boolean;
  selectedDeviceId: string | null;
}) {
  if (state.selectedDeviceId === null) return state.defaultDeviceBluetooth;
  return state.devices.some((device) => device.id === state.selectedDeviceId && device.bluetooth);
}
