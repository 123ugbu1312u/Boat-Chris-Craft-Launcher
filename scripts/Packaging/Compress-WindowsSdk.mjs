import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { brotliCompressSync, brotliDecompressSync, constants } from 'node:zlib';

const [input, output] = process.argv.slice(2);
const assembly = readFileSync(input);
if (existsSync(output)) {
  const cached = readFileSync(output);
  try {
    if (cached.readUInt32LE(0) === assembly.length &&
        brotliDecompressSync(cached.subarray(4), { maxOutputLength: assembly.length }).equals(assembly)) process.exit(0);
  } catch {
    // Regenerate an incomplete intermediate file left by an interrupted publish.
  }
}
const compressed = brotliCompressSync(assembly, { params: {
  [constants.BROTLI_PARAM_QUALITY]: 10,
  [constants.BROTLI_PARAM_LGWIN]: 24
} });
if (!brotliDecompressSync(compressed).equals(assembly)) throw new Error('Windows SDK round-trip failed');
const length = Buffer.alloc(4);
length.writeUInt32LE(assembly.length);
writeFileSync(output, Buffer.concat([length, compressed]));
