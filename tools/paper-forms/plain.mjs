/**
 * A JPEG without the extra segments of its header (colour profile, Exif, comment), as the browser sends a photo and as the server
 * wants it (ADR 0051): the same rule as plainJpeg in web/src/app/features/paper/picture.ts.
 */
export function plain(bytes) {
  const keep = [bytes.subarray(0, 2)];
  let i = 2;
  while (bytes[i] === 0xff && bytes[i + 1] !== 0xda) {
    const end = i + 2 + bytes.readUInt16BE(i + 2);
    if (!((bytes[i + 1] > 0xe0 && bytes[i + 1] <= 0xef) || bytes[i + 1] === 0xfe)) keep.push(bytes.subarray(i, end));
    i = end;
  }
  return Buffer.concat([...keep, bytes.subarray(i)]);
}
