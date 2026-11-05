/**
 * Temperature in Indian practice (ADR 0019 §9): entered and shown in °F by default, °C as a site setting, with a °F / °C
 * switch per entry. Stored as `temperatureC` to 2 decimals, so every one-decimal °F reading comes back as entered, and
 * the unit is stored with the reading. Ranges are checked in the entered unit; nothing is ever converted for the nurse.
 */
export type TempUnit = 'F' | 'C';

/** Living body temperatures, generous at both ends (deep hypothermia, hyperpyrexia); the ranges do not overlap. */
export const TEMP_RANGE: Record<TempUnit, readonly [number, number]> = {
  F: [77, 113],
  C: [25, 45],
};

export type TempCheck =
  | { kind: 'empty' }
  | { kind: 'ok'; celsius: number }
  /** Fits the other unit, not this one: ask "37.4 °F? Did you mean °C?" and let the nurse pick. */
  | { kind: 'slip'; value: number; other: TempUnit }
  | { kind: 'out_of_range'; unit: TempUnit }
  /** Not a plain number with at most one decimal: more decimals would be rounded when stored. */
  | { kind: 'unreadable' };

const round = (x: number, places: number) => Math.round(x * 10 ** places) / 10 ** places;
const inRange = (v: number, u: TempUnit) => v >= TEMP_RANGE[u][0] && v <= TEMP_RANGE[u][1];

export function toCelsius(value: number, unit: TempUnit): number {
  return round(unit === 'F' ? ((value - 32) * 5) / 9 : value, 2);
}

/** A stored reading back in the unit it was entered in, to one decimal. */
export function fromCelsius(celsius: number, unit: TempUnit): number {
  return round(unit === 'F' ? (celsius * 9) / 5 + 32 : celsius, 1);
}

export function checkTemperature(text: string, unit: TempUnit): TempCheck {
  const t = text.trim();
  if (t === '') return { kind: 'empty' };
  if (!/^\d{1,3}(\.\d)?$/.test(t)) return { kind: 'unreadable' };
  const value = Number(t);
  if (inRange(value, unit)) return { kind: 'ok', celsius: toCelsius(value, unit) };
  const other: TempUnit = unit === 'F' ? 'C' : 'F';
  return inRange(value, other) ? { kind: 'slip', value, other } : { kind: 'out_of_range', unit };
}

/** "99.3 °F". A reading saved before units were stored was entered in °C. */
export function showTemperature(celsius: number | null | undefined, unit: unknown): string {
  if (typeof celsius !== 'number') return '';
  const u: TempUnit = unit === 'F' ? 'F' : 'C';
  return `${fromCelsius(celsius, u)} °${u}`;
}

/** The site's default unit, as the session gives it; °F unless the site chose °C. */
export function siteUnit(value: unknown): TempUnit {
  return value === 'C' ? 'C' : 'F';
}
