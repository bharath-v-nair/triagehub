import { base64Of, plainJpeg } from './picture';

describe('the picture that is sent', () => {
  it('loses Exif, colour profile and comment, and keeps the header, the tables and the picture', () => {
    const exif = [0xff, 0xe1, 0, 4, 9, 9];
    const profile = [0xff, 0xe2, 0, 3, 9];
    const comment = [0xff, 0xfe, 0, 3, 9];
    const head = [0xff, 0xd8, 0xff, 0xe0, 0, 4, 1, 1];
    const table = [0xff, 0xdb, 0, 3, 7];
    // Bytes of the picture itself that look like an Exif segment stay.
    const picture = [0xff, 0xda, 0, 2, 5, 0xff, 0xe1, 0, 4, 0xff, 0xd9];
    const all = new Uint8Array([...head, ...exif, ...profile, ...table, ...comment, ...picture]);
    expect([...plainJpeg(all)]).toEqual([...head, ...table, ...picture]);
  });

  it('is written as base64', async () => {
    expect(await base64Of(new Blob([new Uint8Array([0xff, 0xd8, 0xff])]))).toBe('/9j/');
  });
});
