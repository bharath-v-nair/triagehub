/**
 * How sharp a photo is, from 0 (blurred) to about 0.45 (sharp), measured on grey values of 0 to 255 (ADR 0051).
 *
 * The picture is cut into squares. In each square with something written or printed in it, the steepest step between two
 * neighbours is divided by the contrast of the square, so a dark photo is not taken for a blurred one. The result is the middle
 * one of all squares: a photo that is blurred in one corner only still passes. It is measured across and down, and the lower one
 * counts: a phone that shook up and down leaves the upright strokes sharp.
 */
export function sharpness(grey: ArrayLike<number>, width: number, height: number): number {
  const turned = new Float32Array(width * height);
  for (let y = 0; y < height; y++)
    for (let x = 0; x < width; x++) turned[x * height + y] = grey[y * width + x];
  return Math.min(across(grey, width, height), across(turned, height, width));
}

function across(grey: ArrayLike<number>, width: number, height: number): number {
  const smooth = averaged(grey, width, height);
  const sorted = Float32Array.from(smooth).sort();
  const range = sorted[Math.floor(sorted.length * 0.98)] - sorted[Math.floor(sorted.length * 0.02)];
  const least = Math.max(range / 4, 12);
  const found: number[] = [];
  for (let top = 0; top + SQUARE <= height; top += SQUARE)
    for (let left = 0; left + SQUARE <= width; left += SQUARE) {
      let [low, high, step] = [255, 0, 0];
      for (let y = top; y < top + SQUARE; y++)
        for (let x = left; x < left + SQUARE; x++) {
          const v = smooth[y * width + x];
          low = Math.min(low, v);
          high = Math.max(high, v);
          if (x > left) step = Math.max(step, Math.abs(v - smooth[y * width + x - 1]));
        }
      if (high - low > least) found.push(step / (high - low));
    }
  found.sort((a, b) => a - b);
  return found[Math.floor(found.length / 2)] ?? 0;
}

const SQUARE = 32;

/** Each point becomes the mean of 3 by 5 points, so that the grain of a photo in poor light does not count as sharp. */
function averaged(grey: ArrayLike<number>, width: number, height: number): Float32Array {
  const out = new Float32Array(width * height);
  for (let y = 0; y < height; y++)
    for (let x = 0; x < width; x++) {
      let sum = 0;
      for (let j = -2; j <= 2; j++) {
        const row = Math.min(height - 1, Math.max(0, y + j)) * width;
        for (let i = -1; i <= 1; i++) sum += grey[row + Math.min(width - 1, Math.max(0, x + i))];
      }
      out[y * width + x] = sum / 15;
    }
  return out;
}
