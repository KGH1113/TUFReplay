import { describe, expect, test } from "bun:test";
import { readTypedNumber, settleTypedNumber, splitAroundNumber } from "@/shared/lib/typed-number";

describe("typed numbers", () => {
  test("reads numbers as people type them", () => {
    expect(readTypedNumber("18,500")).toBe(18_500);
    expect(readTypedNumber(" 2 500 ")).toBe(2_500);
    expect(readTypedNumber("12.5")).toBe(12.5);
    expect(readTypedNumber("")).toBeNull();
    expect(readTypedNumber("abc")).toBeNull();
    expect(readTypedNumber("-5")).toBeNull();
  });

  test("reads a sign only where the number takes one", () => {
    expect(readTypedNumber("-5", { signed: true })).toBe(-5);
    expect(readTypedNumber("+12", { signed: true })).toBe(12);
    expect(readTypedNumber("−40", { signed: true })).toBe(-40);
    expect(readTypedNumber("--5", { signed: true })).toBeNull();
    expect(readTypedNumber("+", { signed: true })).toBeNull();
  });

  test("keeps a typed number in the slider's range and on its steps", () => {
    expect(settleTypedNumber(100, 64, 8192, 64)).toBe(128);
    expect(settleTypedNumber(99_999, 64, 8192, 64)).toBe(8192);
    expect(settleTypedNumber(0, 1, 31, 1)).toBe(1);
    expect(settleTypedNumber(2.3, 0, 10, 0.5)).toBe(2.5);
    expect(settleTypedNumber(-12.4, -1000, 1000, 1)).toBe(-12);
  });

  test("finds the number in a shown value", () => {
    expect(splitAroundNumber("8192 MB", 8192)).toEqual({
      before: "",
      number: "8192",
      after: " MB",
    });
    expect(splitAroundNumber("+12 ms", 12)).toEqual({ before: "", number: "+12", after: " ms" });
    expect(splitAroundNumber("−12 ms", -12)?.number).toBe("−12");
    expect(splitAroundNumber("-3 dB", -3)?.number).toBe("-3");
    expect(splitAroundNumber("9일", 9)).toEqual({ before: "", number: "9", after: "일" });
    expect(splitAroundNumber("Keep forever", 31)).toBeNull();
  });
});
