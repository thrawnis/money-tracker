import { defineConfig, type Plugin } from 'vite'
import react from '@vitejs/plugin-react'
import { createHash } from 'node:crypto'
import { readdirSync, statSync } from 'node:fs'
import { join, relative } from 'node:path'
import { build as rolldownBuild } from 'rolldown'
import { buildPrecacheList } from './src/pwa/swRules'

/** All files under public/ (copied into the build as-is), as relative paths. */
function publicFiles(dir: string, root = dir): string[] {
  return readdirSync(dir).flatMap(name => {
    const full = join(dir, name);
    return statSync(full).isDirectory() ? publicFiles(full, root) : [relative(root, full).replace(/\\/g, '/')];
  });
}

/**
 * Production builds only: emits /sw.js, a service worker that precaches the
 * app's static build files (never API responses or user data — see
 * src/pwa/swRules.ts). Not used by `npm run dev` or the tests.
 */
function serviceWorker(): Plugin {
  return {
    name: 'money-tracker-service-worker',
    apply: 'build',
    async generateBundle(_options, bundle) {
      const files = [...Object.keys(bundle), ...publicFiles(join(__dirname, 'public'))];
      const precache = buildPrecacheList(files);
      const version = createHash('sha256').update(precache.join('\n')).update(
        Object.values(bundle).map(c => (c.type === 'chunk' ? c.code : String(c.source))).join(''),
      ).digest('hex').slice(0, 12);
      const out = await rolldownBuild({
        input: join(__dirname, 'src/pwa/sw.ts'),
        write: false,
        transform: {
          define: {
            __SW_VERSION__: JSON.stringify(version),
            __SW_PRECACHE__: JSON.stringify(precache),
          },
        },
        output: { format: 'iife', minify: true },
      });
      this.emitFile({ type: 'asset', fileName: 'sw.js', source: out.output[0].code });
    },
  };
}

// https://vite.dev/config/
export default defineConfig({
  plugins: [react(), serviceWorker()],
})
