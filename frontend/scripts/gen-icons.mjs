// Generates the home-screen / PWA icons from public/favicon.svg (the 💰 logo)
// on the app's navy, so they always match the favicon. Run from frontend/:
//
//   node scripts/gen-icons.mjs
//
// Needs Playwright with Chromium (npx playwright install chromium) and an
// emoji font (the logo is an emoji). Writes into public/:
//   apple-touch-icon.png   180×180, opaque (iOS home screen; iOS ignores transparency badly)
//   icon-192.png, icon-512.png                       "any" icons
//   icon-192-maskable.png, icon-512-maskable.png     logo inside the 80% safe zone, opaque
import { readFileSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

// Playwright from this project if installed, else a global install (NODE_PATH).
const { chromium } = await import('playwright').catch(() => createRequire(import.meta.url)('playwright'));

const here = dirname(fileURLToPath(import.meta.url));
const pub = join(here, '..', 'public');
const svg = readFileSync(join(pub, 'favicon.svg'), 'utf8');
const NAVY = '#002a52';   // the header/sidebar colour (--ms-navy)

// [file, size, logo size as a share of the icon, rounded corners (any-purpose only)]
const ICONS = [
  ['apple-touch-icon.png', 180, 0.72, false],
  ['icon-192.png', 192, 0.72, true],
  ['icon-512.png', 512, 0.72, true],
  ['icon-192-maskable.png', 192, 0.5, false],    // maskable: logo well inside the safe zone
  ['icon-512-maskable.png', 512, 0.5, false],
];

const browser = await chromium.launch();
const page = await browser.newPage({ deviceScaleFactor: 1 });
for (const [file, size, share, rounded] of ICONS) {
  await page.setViewportSize({ width: size, height: size });
  const logo = Math.round(size * share);
  await page.setContent(`<!doctype html><html><body style="margin:0;background:transparent">
    <div style="width:${size}px;height:${size}px;display:flex;align-items:center;justify-content:center;
      background:${NAVY};border-radius:${rounded ? Math.round(size * 0.18) : 0}px">
      <img src="data:image/svg+xml;base64,${Buffer.from(svg).toString('base64')}" width="${logo}" height="${logo}">
    </div></body></html>`);
  await page.waitForTimeout(100);
  const png = await page.screenshot({ type: 'png', omitBackground: rounded, clip: { x: 0, y: 0, width: size, height: size } });
  writeFileSync(join(pub, file), png);
  console.log('wrote', file);
}
await browser.close();
