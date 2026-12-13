/**
 * A number as people type it, with or without digit grouping; null when it is not one.
 * A signed number may start with +, - or the − that offsets are shown with.
 */
export function readTypedNumber(text: string, { signed = false } = {}): number | null {
  const plain = text.replace(/[\s,]/g, "").replace(/^−/, "-");
  const number = signed ? /^[+-]?(\d+(\.\d*)?|\.\d+)$/ : /^(\d+(\.\d*)?|\.\d+)$/;
  if (!number.test(plain)) return null;
  return Number(plain);
}

/** A typed number kept in the slider's range and on its steps. */
export function settleTypedNumber(value: number, min: number, max: number, step: number) {
  const stepped = min + Math.round((value - min) / step) * step;
  // Steps like 0.5 add up with float error; keep as many decimals as the step has.
  const decimals = (String(step).split(".")[1] ?? "").length;
  return Math.min(max, Math.max(min, Number(stepped.toFixed(decimals))));
}

/**
 * Where the number sits in a shown value, such as "+12" in "+12 ms", so it alone can
 * be typed over. Null when the value is shown as a word, such as "Keep forever".
 */
export function splitAroundNumber(text: string, value: number) {
  const digits = String(Math.abs(value));
  const candidates =
    value > 0 ? [`+${digits}`, digits] : value < 0 ? [`−${digits}`, `-${digits}`] : [digits];
  for (const number of candidates) {
    const at = text.indexOf(number);
    if (at >= 0)
      return { before: text.slice(0, at), number, after: text.slice(at + number.length) };
  }
  return null;
}
