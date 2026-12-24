import { describe, expect, test } from "bun:test";

import { chosenMicrophone } from "@/models/microphone/microphone-model";

const microphone = (id: string, name = id) => ({
  id,
  name,
  minFrequency: 48_000,
  maxFrequency: 48_000,
  bluetooth: false,
});
const builtIn = microphone("BuiltInMicrophoneDevice", "MacBook Pro Microphone");
const usb = microphone("AppleUSBAudioEngine:Maker Inc.:Desk Mic:20190105:2", "Desk Mic");
const iPhone = microphone("14846091-0983-43F8-ABED-83A700000001", "iPhone Microphone");

describe("the chosen microphone", () => {
  test("is the system default until the player picks one", () => {
    expect(chosenMicrophone({ devices: [builtIn], selectedDeviceId: null })).toBeNull();
  });

  test("goes by its name while it is connected", () => {
    expect(chosenMicrophone({ devices: [builtIn, usb], selectedDeviceId: usb.id })).toEqual({
      id: usb.id,
      name: "Desk Mic",
      connected: true,
    });
  });

  test("keeps its name when it is unplugged, as far as its ID tells", () => {
    const name = (devices: ReturnType<typeof microphone>[], selectedDeviceId: string) => {
      const chosen = chosenMicrophone({ devices, selectedDeviceId });
      expect(chosen?.connected).toBe(false);
      return chosen?.name;
    };
    expect(name([builtIn], usb.id)).toBe("Desk Mic");
    expect(name([], usb.id)).toBe("Desk Mic");
    // Windows and Linux know devices by name.
    expect(name([microphone("Microphone (Realtek)")], "Desk Mic (USB)")).toBe("Desk Mic (USB)");
    // A code is never shown.
    expect(name([builtIn], iPhone.id)).toBeNull();
    expect(name([], iPhone.id)).toBeNull();
    expect(name([builtIn], "AppleUSBAudioEngine::")).toBeNull();
  });

  test("is found by the name that older versions saved, unless two devices share it", () => {
    expect(chosenMicrophone({ devices: [builtIn, usb], selectedDeviceId: "Desk Mic" })).toEqual({
      id: usb.id,
      name: "Desk Mic",
      connected: true,
    });
    const twin = microphone("AppleUSBAudioEngine:Maker Inc.:Desk Mic:20190106:2", "Desk Mic");
    expect(
      chosenMicrophone({ devices: [usb, twin], selectedDeviceId: "Desk Mic" })?.connected,
    ).toBe(false);
  });
});
