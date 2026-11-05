import { checkTemperature, fromCelsius, showTemperature, toCelsius } from './temperature';

describe('temperature (ADR 0019 §9: °F by default, °C per entry, never auto-converted)', () => {
  it('stores °F as °C to 2 decimals, and every one-decimal °F reading round-trips', () => {
    expect(toCelsius(98.6, 'F')).toBe(37);
    expect(toCelsius(99.3, 'F')).toBe(37.39);
    expect(toCelsius(37.4, 'C')).toBe(37.4);
    for (let tenths = 770; tenths <= 1130; tenths++) {
      const f = tenths / 10;
      expect(fromCelsius(toCelsius(f, 'F'), 'F')).toBe(f);
    }
    for (let tenths = 250; tenths <= 450; tenths++) {
      const c = tenths / 10;
      expect(fromCelsius(toCelsius(c, 'C'), 'C')).toBe(c);
    }
  });

  it('accepts a reading inside the range of the unit it was entered in', () => {
    expect(checkTemperature('99.3', 'F')).toEqual({ kind: 'ok', celsius: 37.39 });
    expect(checkTemperature('37.4', 'C')).toEqual({ kind: 'ok', celsius: 37.4 });
    expect(checkTemperature(' 102 ', 'F')).toEqual({ kind: 'ok', celsius: 38.89 });
    // Range ends are in range, in the entered unit.
    expect(checkTemperature('77', 'F').kind).toBe('ok');
    expect(checkTemperature('113', 'F').kind).toBe('ok');
    expect(checkTemperature('25', 'C').kind).toBe('ok');
    expect(checkTemperature('45', 'C').kind).toBe('ok');
  });

  it('asks, never converts, when the number fits the other unit far better', () => {
    expect(checkTemperature('37.4', 'F')).toEqual({ kind: 'slip', value: 37.4, other: 'C' });
    expect(checkTemperature('99.1', 'C')).toEqual({ kind: 'slip', value: 99.1, other: 'F' });
  });

  it('flags a reading that fits neither unit, and one that is not a plain one-decimal number', () => {
    expect(checkTemperature('60', 'F')).toEqual({ kind: 'out_of_range', unit: 'F' });
    expect(checkTemperature('120', 'C')).toEqual({ kind: 'out_of_range', unit: 'C' });
    expect(checkTemperature('0', 'C')).toEqual({ kind: 'out_of_range', unit: 'C' });
    // More decimals would be rounded when stored: never silently (ADR 0019 §9).
    expect(checkTemperature('99.25', 'F')).toEqual({ kind: 'unreadable' });
    expect(checkTemperature('1e2', 'F')).toEqual({ kind: 'unreadable' });
    expect(checkTemperature('abc', 'F')).toEqual({ kind: 'unreadable' });
    expect(checkTemperature('', 'F')).toEqual({ kind: 'empty' });
    expect(checkTemperature('   ', 'C')).toEqual({ kind: 'empty' });
  });

  it('shows a stored reading in the unit it was entered in; an old reading with no unit in °C', () => {
    expect(showTemperature(37.39, 'F')).toBe('99.3 °F');
    expect(showTemperature(37.4, 'C')).toBe('37.4 °C');
    expect(showTemperature(37.4, undefined)).toBe('37.4 °C');
    expect(showTemperature(null, 'F')).toBe('');
  });
});
