// Draws a small, valid PNG without any library.
import { crc32, deflateSync } from "node:zlib";

function chunk(type, data) {
  const body = Buffer.concat([Buffer.from(type, "ascii"), data]);
  const length = Buffer.alloc(4);
  const checksum = Buffer.alloc(4);
  length.writeUInt32BE(data.length);
  checksum.writeUInt32BE(crc32(body));
  return Buffer.concat([length, body, checksum]);
}

/** A colored box on white. A different seed gives a different file. */
export function samplePng(width, height, seed = 0) {
  const row = (y) => {
    const pixels = Buffer.alloc(1 + width * 3, 255);
    pixels[0] = 0;
    if (y > height / 4 && y < height / 2) {
      for (let x = Math.floor(width / 4); x < width / 2; x += 1) {
        pixels.writeUIntBE((0x1f4fd8 + seed) % 0xffffff, 1 + x * 3, 3);
      }
    }
    return pixels;
  };
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width, 0);
  header.writeUInt32BE(height, 4);
  header.set([8, 2], 8);
  const rows = Buffer.concat(Array.from({ length: height }, (_, y) => row(y)));
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk("IHDR", header),
    chunk("IDAT", deflateSync(rows)),
    chunk("IEND", Buffer.alloc(0)),
  ]);
}
