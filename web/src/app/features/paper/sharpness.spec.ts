import { sharpness } from './sharpness';

const [W, H] = [128, 128];

/** A net of dark strokes, 6 wide and 16 apart, with soft edges of `soft` points; `light` makes the whole photo darker. */
function strokes(soft: number, light = 1, grain = 0, softDown = soft): number[] {
  return Array.from({ length: W * H }, (_, i) => {
    const edge = (at: number, width: number) =>
      Math.min(1, Math.max(0, (Math.abs((at % 16) - 8) - 3) / width + 0.5));
    const paper = Math.min(edge(i % W, soft), edge(Math.floor(i / W), softDown));
    // A fixed pattern in place of real grain, so that the test gives the same answer each time.
    return (40 + 190 * paper) * light + (((i * 7919) % 17) / 8 - 1) * grain;
  });
}

describe('how sharp a photo is', () => {
  it('sharp strokes give more than soft ones, and a dark photo is not a blurred one', () => {
    const [sharp, soft] = [sharpness(strokes(1), W, H), sharpness(strokes(9), W, H)];
    expect(sharp).toBeGreaterThan(0.3);
    expect(soft).toBeLessThan(0.2);
    expect(sharpness(strokes(1, 0.4), W, H)).toBeCloseTo(sharp, 1);
  });

  it('a photo shaken in one direction only is blurred', () => {
    expect(sharpness(strokes(1, 1, 0, 9), W, H)).toBeLessThan(0.2);
    expect(sharpness(strokes(9, 1, 0, 1), W, H)).toBeLessThan(0.2);
  });

  it('grain does not make a blurred photo sharp', () => {
    expect(sharpness(strokes(9, 1, 8), W, H)).toBeLessThan(0.2);
  });

  it('a photo with nothing on it is not sharp', () => {
    expect(sharpness(new Array<number>(W * H).fill(200), W, H)).toBe(0);
  });
});
