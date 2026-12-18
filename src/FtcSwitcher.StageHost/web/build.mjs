import { build } from 'esbuild';
import { copyFileSync, existsSync, mkdirSync } from 'node:fs';
import { resolve } from 'node:path';

const distDir = resolve('dist');
mkdirSync(distDir, { recursive: true });

await build({
  entryPoints: ['src/main.js'],
  bundle: true,
  format: 'esm',
  platform: 'browser',
  target: ['chrome120'],
  sourcemap: false,
  minify: true,
  outfile: resolve(distDir, 'main.bundle.js'),
});

copyFileSync(resolve('index.html'), resolve(distDir, 'index.html'));
copyFileSync(resolve('styles.css'), resolve(distDir, 'styles.css'));

for (const optional of ['effekseer.min.js', 'effekseer.wasm']) {
  const src = resolve(optional);
  if (existsSync(src)) {
    copyFileSync(src, resolve(distDir, optional));
  }
}

console.log('StageHost web assets built to dist/');
