const pacificTime = new Intl.DateTimeFormat("en-US", {
  timeZone: "America/Los_Angeles",
  hourCycle: "h23",
  hour: "numeric",
  minute: "numeric",
  second: "numeric",
});

const hourMs = 3_600_000;

/** When YouTube's daily allowance starts again: the next midnight in Pacific time. */
export function nextQuotaReset(now: Date = new Date()): Date {
  const secondsLeft = 24 * 3_600 - pacificSecondsOfDay(now);
  const guess = Math.floor(now.getTime() / 1_000) * 1_000 + secondsLeft * 1_000;
  // On the two days a year when the clocks change, the day is an hour shorter or longer.
  for (const shift of [0, -hourMs, hourMs])
    if (pacificSecondsOfDay(new Date(guess + shift)) === 0) return new Date(guess + shift);
  return new Date(guess);
}

function pacificSecondsOfDay(date: Date) {
  const parts = Object.fromEntries(
    pacificTime.formatToParts(date).map((part) => [part.type, Number(part.value)]),
  );
  return parts.hour * 3_600 + parts.minute * 60 + parts.second;
}
