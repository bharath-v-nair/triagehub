import type { Cover } from './photo-view';
import { sharpness } from './sharpness';

/** The server takes at most this much, so that the request passes the web server in front (ADR 0051). */
const MAX_BYTES = 700_000;
const LONGEST = 1700;

/** Draws the photo, upright and not larger than needed, with the covers as part of the picture. */
export function draw(
  canvas: HTMLCanvasElement,
  photo: ImageBitmap,
  covers: readonly Cover[],
): void {
  const scale = Math.min(1, LONGEST / Math.max(photo.width, photo.height));
  canvas.width = Math.round(photo.width * scale);
  canvas.height = Math.round(photo.height * scale);
  const pen = canvas.getContext('2d')!;
  pen.drawImage(photo, 0, 0, canvas.width, canvas.height);
  pen.fillStyle = '#000';
  const [w, h] = [canvas.width / 100, canvas.height / 100];
  for (const c of covers) pen.fillRect(c.x * w, c.y * h, c.w * w, c.h * h);
}

/**
 * Below this a photo is refused. Chosen on drawn forms: 0.11 where the model made up seven values, 0.23 where it read all of them
 * right, 0.39 or more for the rest (docs/evals/paper-photo.md). Not tested on real photos.
 */
const SHARP_ENOUGH = 0.2;

/** Always measured at the size that is sent, so a very small photo counts as blurred too. */
export function isBlurred(photo: ImageBitmap): boolean {
  const scale = LONGEST / Math.max(photo.width, photo.height);
  const canvas = document.createElement('canvas');
  canvas.width = Math.round(photo.width * scale);
  canvas.height = Math.round(photo.height * scale);
  const pen = canvas.getContext('2d', { willReadFrequently: true })!;
  pen.drawImage(photo, 0, 0, canvas.width, canvas.height);
  const { data, width, height } = pen.getImageData(0, 0, canvas.width, canvas.height);
  const grey = new Float32Array(width * height);
  for (let i = 0; i < grey.length; i++)
    grey[i] = 0.299 * data[4 * i] + 0.587 * data[4 * i + 1] + 0.114 * data[4 * i + 2];
  return sharpness(grey, width, height) < SHARP_ENOUGH;
}

/** A new JPEG of what the canvas shows: the camera's data (place, time, device) is not in it. Null when it stays too large. */
export async function jpegOf(canvas: HTMLCanvasElement): Promise<Blob | null> {
  for (const quality of [0.8, 0.65, 0.5, 0.35]) {
    const blob = await new Promise<Blob | null>((r) => canvas.toBlob(r, 'image/jpeg', quality));
    if (blob?.type !== 'image/jpeg') return null;
    const plain = plainJpeg(new Uint8Array(await blob.arrayBuffer()));
    if (plain.length <= MAX_BYTES) return new Blob([plain], { type: 'image/jpeg' });
  }
  return null;
}

/**
 * The JPEG without its extra segments (Exif, colour profile, comment). Some browsers, Safari among them, may write an Exif block
 * of their own into a new picture, and the server refuses every one: it cannot tell it from a camera's.
 */
export function plainJpeg(bytes: Uint8Array<ArrayBuffer>): Uint8Array<ArrayBuffer> {
  const keep = [bytes.subarray(0, 2)];
  let i = 2;
  while (i + 4 <= bytes.length && bytes[i] === 0xff && bytes[i + 1] !== 0xda) {
    const marker = bytes[i + 1];
    const end = i + 2 + (bytes[i + 2] << 8) + bytes[i + 3];
    if (!((marker > 0xe0 && marker <= 0xef) || marker === 0xfe)) keep.push(bytes.subarray(i, end));
    i = end;
  }
  keep.push(bytes.subarray(i));
  const plain = new Uint8Array(keep.reduce((n, part) => n + part.length, 0));
  let at = 0;
  for (const part of keep) {
    plain.set(part, at);
    at += part.length;
  }
  return plain;
}

export async function base64Of(blob: Blob): Promise<string> {
  const bytes = new Uint8Array(await blob.arrayBuffer());
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000)
    text += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(text);
}
