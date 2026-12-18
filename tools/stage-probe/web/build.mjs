import { build } from 'esbuild';
import { copyFileSync, existsSync, mkdirSync } from 'node:fs';
import { resolve } from 'node:path';

const distDir = resolve('dist');
mkdirSync(distDir, { recursive: true });

await build({
  entryPoints: ['main.js'],
  bundle: true,
  format: 'esm',
  platform: 'browser',
  target: ['chrome120'],
  sourcemap: false,
  minify: true,
  outfile: resolve(distDir, 'main.bundle.js'),
});

copyFileSync(resolve('index.html'), resolve(distDir, 'index.html'));
if (existsSync(resolve('effekseer.min.js'))) {
  copyFileSync(resolve('effekseer.min.js'), resolve(distDir, 'effekseer.min.js'));
}
if (existsSync(resolve('effekseer.wasm'))) {
  copyFileSync(resolve('effekseer.wasm'), resolve(distDir, 'effekseer.wasm'));
}
console.log('StageProbe web assets built to dist/');
