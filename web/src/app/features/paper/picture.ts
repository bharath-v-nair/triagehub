import type { Cover } from './photo-view';

/** The server takes at most this much, so that the request passes the web server in front (ADR 0051). */
const MAX_BYTES = 700_000;
const LONGEST = 1700;

/** Draws the photo, upright and not larger than needed, with the cover as part of the picture. */
export function draw(canvas: HTMLCanvasElement, photo: ImageBitmap, cover: Cover | null): void {
  const scale = Math.min(1, LONGEST / Math.max(photo.width, photo.height));
  canvas.width = Math.round(photo.width * scale);
  canvas.height = Math.round(photo.height * scale);
  const pen = canvas.getContext('2d')!;
  pen.drawImage(photo, 0, 0, canvas.width, canvas.height);
  if (!cover) return;
  pen.fillStyle = '#000';
  const [w, h] = [canvas.width / 100, canvas.height / 100];
  pen.fillRect(cover.x * w, cover.y * h, cover.w * w, cover.h * h);
}

/** A new JPEG of what the canvas shows: the camera's data (place, time, device) is not in it. Null when it stays too large. */
export async function jpegOf(canvas: HTMLCanvasElement): Promise<Blob | null> {
  for (const quality of [0.8, 0.65, 0.5, 0.35]) {
    const blob = await new Promise<Blob | null>((r) => canvas.toBlob(r, 'image/jpeg', quality));
    if (blob && blob.type === 'image/jpeg' && blob.size <= MAX_BYTES) return blob;
  }
  return null;
}

export async function base64Of(blob: Blob): Promise<string> {
  const bytes = new Uint8Array(await blob.arrayBuffer());
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000)
    text += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(text);
}
