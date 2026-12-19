import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';
import { ComparisonResultSummary, RunCompatibilityMetadata } from './types';

interface DecodedPng {
  width: number;
  height: number;
  rgba: Buffer;
}

const PNG_SIG = Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]);

function paethPredictor(a: number, b: number, c: number): number {
  const p = a + b - c;
  const pa = Math.abs(p - a);
  const pb = Math.abs(p - b);
  const pc = Math.abs(p - c);
  if (pa <= pb && pa <= pc) return a;
  if (pb <= pc) return b;
  return c;
}

function crc32(buf: Buffer): number {
  let c = 0xffffffff;
  for (let i = 0; i < buf.length; i++) {
    c ^= buf[i];
    for (let k = 0; k < 8; k++) c = (c >>> 1) ^ (0xedb88320 & -(c & 1));
  }
  return (c ^ 0xffffffff) >>> 0;
}

function pngChunk(type: string, data: Buffer): Buffer {
  const len = Buffer.alloc(4);
  len.writeUInt32BE(data.length, 0);
  const typeBuf = Buffer.from(type, 'ascii');
  const crcBuf = Buffer.alloc(4);
  crcBuf.writeUInt32BE(crc32(Buffer.concat([typeBuf, data])), 0);
  return Buffer.concat([len, typeBuf, data, crcBuf]);
}

/** Pure-Node PNG decoder supporting 8-bit RGB/RGBA non-interlaced PNGs (Playwright output). */
export function decodePng(filePath: string): DecodedPng {
  const buf = fs.readFileSync(filePath);
  if (!buf.subarray(0, 8).equals(PNG_SIG)) throw new Error(`Invalid PNG signature: ${filePath}`);
  let offset = 8;
  let width = 0;
  let height = 0;
  let colorType = 6;
  const idatParts: Buffer[] = [];
  while (offset < buf.length) {
    const length = buf.readUInt32BE(offset);
    const type = buf.subarray(offset + 4, offset + 8).toString('ascii');
    const data = buf.subarray(offset + 8, offset + 8 + length);
    offset += 12 + length;
    if (type === 'IHDR') {
      width = data.readUInt32BE(0);
      height = data.readUInt32BE(4);
      const bitDepth = data[8];
      colorType = data[9];
      if (bitDepth !== 8 || (colorType !== 6 && colorType !== 2)) {
        throw new Error(`Unsupported PNG format (bitDepth=${bitDepth}, colorType=${colorType})`);
      }
    } else if (type === 'IDAT') {
      idatParts.push(data);
    } else if (type === 'IEND') {
      break;
    }
  }
  const bpp = colorType === 6 ? 4 : 3;
  const stride = width * bpp;
  const raw = zlib.inflateSync(Buffer.concat(idatParts));
  const recon = Buffer.alloc(height * stride);
  for (let y = 0; y < height; y++) {
    const filter = raw[y * (stride + 1)];
    const rowStart = y * (stride + 1) + 1;
    const outStart = y * stride;
    for (let x = 0; x < stride; x++) {
      const val = raw[rowStart + x];
      const left = x >= bpp ? recon[outStart + x - bpp] : 0;
      const up = y > 0 ? recon[outStart - stride + x] : 0;
      const upLeft = y > 0 && x >= bpp ? recon[outStart - stride + x - bpp] : 0;
      let res = val;
      if (filter === 1) res = (val + left) & 0xff;
      else if (filter === 2) res = (val + up) & 0xff;
      else if (filter === 3) res = (val + Math.floor((left + up) / 2)) & 0xff;
      else if (filter === 4) res = (val + paethPredictor(left, up, upLeft)) & 0xff;
      recon[outStart + x] = res;
    }
  }
  const rgba = Buffer.alloc(width * height * 4);
  for (let i = 0, p = 0; i < width * height; i++, p += bpp) {
    rgba[i * 4] = recon[p];
    rgba[i * 4 + 1] = recon[p + 1];
    rgba[i * 4 + 2] = recon[p + 2];
    rgba[i * 4 + 3] = bpp === 4 ? recon[p + 3] : 255;
  }
  return { width, height, rgba };
}

/** Pure-Node RGBA PNG encoder (zero external native dependencies). */
export function encodePng(width: number, height: number, rgba: Buffer): Buffer {
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(width, 0);
  ihdr.writeUInt32BE(height, 4);
  ihdr[8] = 8; // bit depth
  ihdr[9] = 6; // RGBA
  const scanlines = Buffer.alloc(height * (width * 4 + 1));
  for (let y = 0; y < height; y++) {
    scanlines[y * (width * 4 + 1)] = 0;
    rgba.copy(scanlines, y * (width * 4 + 1) + 1, y * width * 4, (y + 1) * width * 4);
  }
  const idat = zlib.deflateSync(scanlines);
  return Buffer.concat([PNG_SIG, pngChunk('IHDR', ihdr), pngChunk('IDAT', idat), pngChunk('IEND', Buffer.alloc(0))]);
}

export interface CompareOptions {
  baselineFile: string;
  actualFile: string;
  diffOutFile: string;
  baselineMetaFile?: string;
  currentMeta?: Partial<RunCompatibilityMetadata>;
  channelThreshold?: number;
  maxDiffRatio?: number;
}

/**
 * Operational screenshot comparison engine (P772-F06):
 * - detects missing baselines
 * - checks environment compatibility (browser, OS, viewport)
 * - generates diff PNG highlighting changed pixels in magenta
 */
export function compareScreenshots(opts: CompareOptions): ComparisonResultSummary {
  if (!fs.existsSync(opts.baselineFile)) {
    return { status: 'missing-baseline', actualPath: opts.actualFile, reason: 'No approved baseline image exists.' };
  }
  if (opts.baselineMetaFile && fs.existsSync(opts.baselineMetaFile) && opts.currentMeta) {
    const baseMeta = JSON.parse(fs.readFileSync(opts.baselineMetaFile, 'utf8'));
    if (
      (baseMeta.browserVersion && opts.currentMeta.browserVersion && baseMeta.browserVersion !== opts.currentMeta.browserVersion) ||
      (baseMeta.os && opts.currentMeta.os && baseMeta.os !== opts.currentMeta.os)
    ) {
      return {
        status: 'incompatible-environment',
        expectedPath: opts.baselineFile,
        actualPath: opts.actualFile,
        reason: `Baseline environment (${baseMeta.os}/${baseMeta.browserVersion}) differs from current (${opts.currentMeta.os}/${opts.currentMeta.browserVersion}).`,
      };
    }
  }

  const expected = decodePng(opts.baselineFile);
  const actual = decodePng(opts.actualFile);
  const threshold = opts.channelThreshold ?? 12;
  const maxRatio = opts.maxDiffRatio ?? 0.001;

  if (expected.width !== actual.width || expected.height !== actual.height) {
    return {
      status: 'mismatch',
      expectedPath: opts.baselineFile,
      actualPath: opts.actualFile,
      diffPixels: expected.width * expected.height,
      totalPixels: expected.width * expected.height,
      diffRatio: 1,
      reason: `Dimension mismatch: expected ${expected.width}×${expected.height}, got ${actual.width}×${actual.height}.`,
    };
  }

  const totalPixels = expected.width * expected.height;
  const diffRgba = Buffer.alloc(totalPixels * 4);
  let diffPixels = 0;

  for (let i = 0; i < totalPixels; i++) {
    const o = i * 4;
    const dr = Math.abs(expected.rgba[o] - actual.rgba[o]);
    const dg = Math.abs(expected.rgba[o + 1] - actual.rgba[o + 1]);
    const db = Math.abs(expected.rgba[o + 2] - actual.rgba[o + 2]);
    if (dr > threshold || dg > threshold || db > threshold) {
      diffPixels += 1;
      diffRgba[o] = 225;
      diffRgba[o + 1] = 29;
      diffRgba[o + 2] = 72;
      diffRgba[o + 3] = 255;
    } else {
      // Dim unchanged pixels so differences stand out clearly
      diffRgba[o] = Math.round(actual.rgba[o] * 0.35 + 165);
      diffRgba[o + 1] = Math.round(actual.rgba[o + 1] * 0.35 + 165);
      diffRgba[o + 2] = Math.round(actual.rgba[o + 2] * 0.35 + 165);
      diffRgba[o + 3] = 255;
    }
  }

  const diffRatio = totalPixels === 0 ? 0 : diffPixels / totalPixels;
  fs.mkdirSync(path.dirname(opts.diffOutFile), { recursive: true });
  fs.writeFileSync(opts.diffOutFile, encodePng(expected.width, expected.height, diffRgba));

  return {
    status: diffRatio <= maxRatio ? 'matched' : 'mismatch',
    diffPixels,
    totalPixels,
    diffRatio: Math.round(diffRatio * 100000) / 100000,
    expectedPath: opts.baselineFile,
    actualPath: opts.actualFile,
    diffPath: opts.diffOutFile,
  };
}

/** Explicitly guarded baseline write — refuses to overwrite approved baselines without authorization flag. */
export function approveBaseline(actualFile: string, baselineFile: string, metaFile: string, meta: Partial<RunCompatibilityMetadata>, allowOverwrite = false): void {
  if (fs.existsSync(baselineFile) && !allowOverwrite) {
    throw new Error(`Refusing to overwrite approved baseline without explicit authorization: ${baselineFile}`);
  }
  fs.mkdirSync(path.dirname(baselineFile), { recursive: true });
  fs.copyFileSync(actualFile, baselineFile);
  fs.writeFileSync(metaFile, JSON.stringify({ ...meta, approvedAt: new Date().toISOString() }, null, 2));
}
