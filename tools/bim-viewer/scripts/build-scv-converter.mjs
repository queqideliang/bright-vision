import { copyFile, mkdir, readFile, readdir, stat, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import { build } from 'rolldown';

const directory = path.resolve(process.argv[2] || '');
if (!process.argv[2]) throw new Error('Supply a new output directory.');
if (process.platform !== 'win32' || process.arch !== 'x64' || Number(process.versions.node.split('.')[0]) < 24)
  throw new Error('Build with Node 24+ for Windows x64.');
await mkdir(directory, { recursive: true });
if ((await readdir(directory)).length) throw new Error('Converter output directory must be empty.');
const prefix = 'Bright.Vision.Converter';
const runtime = `${prefix}.node.exe`, script = `${prefix}.cjs`, license = `${prefix}.LICENSE`;
const root = fileURLToPath(new URL('../', import.meta.url));
const nodeLicense = await readFile(path.join(root, '..', 'bright-revit-exporter', 'converter-licenses', `node-${process.version}.LICENSE`), 'utf8');
if (!nodeLicense.includes('Node.js contributors') || nodeLicense.length < 10000) throw new Error('Missing complete Node runtime license.');
await build({ cwd: root, input: fileURLToPath(new URL('./revit-convert.mjs', import.meta.url)), platform: 'node',
  output: { file: path.join(directory, script), format: 'cjs', codeSplitting: false, sourcemap: false },
});
await copyFile(process.execPath, path.join(directory, runtime));
const licenses = ['BRIGHT VISION SCV converter\nCopyright 2026 BRIGHT VISION\nOwn source: Apache-2.0.\n',
  await readFile(path.join(root, 'LICENSE'), 'utf8'),
  `\nNode.js ${process.version}\n${nodeLicense}`,
  `\nThree.js\n${await readFile(path.join(root, 'node_modules/three/LICENSE'), 'utf8')}`,
  `\nfflate\n${await readFile(path.join(root, 'node_modules/fflate/LICENSE'), 'utf8')}`];
await writeFile(path.join(directory, license), licenses.join('\n'), 'utf8');
const files = [];
for (const name of [runtime, script, license]) {
  const data = await readFile(path.join(directory, name));
  files.push({ name, size: (await stat(path.join(directory, name))).size, sha256: createHash('sha256').update(data).digest('hex') });
}
const manifest = { protocol: 'BV.SCV.Converter/1', schemaVersion: 1, runtimeVersion: process.version,
  platform: 'win32-x64', files, source: 'Independent BRIGHT VISION converter; no vendor plugin code or runtime files.' };
await writeFile(path.join(directory, `${prefix}.json`), JSON.stringify(manifest, null, 2), 'utf8');
console.log(JSON.stringify({ directory, files, runtimeVersion: process.version, installed: false }, null, 2));
