// Renders the ThixCleaner logo (branding/*.svg) into every file the apps need, with Playwright's headless shell.
//
//   cd tools && npm install && node render-icons.js
//
// Detail levels (see branding/README.md):
//   16-32 px   logo-small.svg  (a big plain broom and one sparkle on a full-bleed tile)
//   48+ px     logo-icon.svg   (the straw broom with frayed bristles, band and cord, a big and a small sparkle)
//   tray       logo-tray.svg   (one colour; macOS template image, the bottom right free for the state mark)
//   cloud      logo-cloud.svg  (full-bleed tile with a cloud badge: home screen icons, maskable)
//   full       logo-full.svg   (icon + word mark "ThixCleaner")
// Output:
//   branding/png/*                                 every size as PNG (the macOS packaging script builds the .icns from them)
//   src/ThixCleaner/Assets/thixcleaner.ico         Windows program and window icon (16-32 from logo-small, 40-256 from logo-icon)
//   src/ThixCleaner/Assets/tray-windows.ico        Windows tray icon (the small colour tile: reads on light and dark task bars)
//   src/ThixCleaner/Assets/tray-macos.png          macOS menu bar template image (22 pt @2x)
//   src/ThixCleaner/Assets/logo-256.png            window logo (title bar, setup, About page)
//   src/ThixCleaner/Assets/logo-64.png             the mark of the Windows tray (logo-small at 64 px; MatTray adds the state dot)
'use strict';

const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright-core');

const root = path.resolve(__dirname, '..');
const branding = path.join(root, 'branding');
const pngDir = path.join(branding, 'png');
const appAssets = path.join(root, 'src', 'ThixCleaner', 'Assets');

const svg = (name) => fs.readFileSync(path.join(branding, name), 'utf8');

// The width and height an SVG declares on its root element.
function declaredSize(source) {
  const width = /<svg[^>]*?\swidth="(\d+)"/.exec(source);
  const height = /<svg[^>]*?\sheight="(\d+)"/.exec(source);
  return { width: Number(width[1]), height: Number(height[1]) };
}

// An SVG drawn at a size, optionally scaled inside the canvas (macOS icons keep a margin around the tile).
function page(source, size, scale = 1) {
  const inner = size * scale;
  const offset = (size - inner) / 2;
  const sized = source
    .replace(/<svg([^>]*?)\swidth="[^"]*"/, '<svg$1')
    .replace(/<svg([^>]*?)\sheight="[^"]*"/, '<svg$1')
    .replace('<svg', `<svg width="${inner}" height="${inner}"`);
  return `<!doctype html><html><head><style>html,body{margin:0;padding:0;background:transparent}` +
    `div{position:absolute;left:${offset}px;top:${offset}px;width:${inner}px;height:${inner}px}svg{display:block}</style></head>` +
    `<body><div>${sized}</div></body></html>`;
}

async function screenshot(browser, html, width, height) {
  const context = await browser.newContext({ viewport: { width, height }, deviceScaleFactor: 1 });
  const tab = await context.newPage();
  await tab.setContent(html);
  const bytes = await tab.screenshot({ omitBackground: true, clip: { x: 0, y: 0, width, height } });
  await context.close();
  return bytes;
}

const render = (browser, source, size, scale = 1) => screenshot(browser, page(source, size, scale), size, size);

// ICO with PNG entries (Windows Vista and later).
function ico(images) {
  const header = Buffer.alloc(6 + 16 * images.length);
  header.writeUInt16LE(0, 0);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(images.length, 4);
  let offset = header.length;
  images.forEach(({ size, bytes }, i) => {
    const at = 6 + 16 * i;
    header.writeUInt8(size >= 256 ? 0 : size, at);
    header.writeUInt8(size >= 256 ? 0 : size, at + 1);
    header.writeUInt8(0, at + 2);
    header.writeUInt8(0, at + 3);
    header.writeUInt16LE(1, at + 4);
    header.writeUInt16LE(32, at + 6);
    header.writeUInt32LE(bytes.length, at + 8);
    header.writeUInt32LE(offset, at + 12);
    offset += bytes.length;
  });
  return Buffer.concat([header, ...images.map((image) => image.bytes)]);
}

const write = (dir, name, bytes) => fs.writeFileSync(path.join(dir, name), bytes);

(async () => {
  for (const dir of [pngDir, appAssets]) fs.mkdirSync(dir, { recursive: true });
  const browser = await chromium.launch({ ...__launchTarget('msedge'), headless: true });
  try {
    const small = svg('logo-small.svg');
    const icon = svg('logo-icon.svg');
    const tray = svg('logo-tray.svg');
    const cloud = svg('logo-cloud.svg');
    const full = svg('logo-full.svg');
    const forSize = (size) => (size <= 32 ? small : icon);

    // App icon in every size.
    const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256, 512, 1024];
    const bySize = {};
    for (const size of sizes) {
      bySize[size] = await render(browser, forSize(size), size);
      write(pngDir, `thixcleaner-${size}.png`, bySize[size]);
    }

    // macOS app icon: the tile keeps Apple's margin (the 224 tile of logo-icon at 0.92 = 824 of 1024).
    for (const size of [16, 32, 64, 128, 256, 512, 1024]) {
      write(pngDir, `thixcleaner-mac-${size}.png`, await render(browser, forSize(size), size, 0.92));
    }

    // Windows program icon.
    const icoSizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
    write(appAssets, 'thixcleaner.ico', ico(icoSizes.map((size) => ({ size, bytes: bySize[size] }))));
    write(appAssets, 'logo-256.png', bySize[256]);

    // Tray: Windows uses the small colour tile (reads on light and dark task bars), macOS the template glyph (22 pt menu bar).
    // logo-64.png is the mark of the Windows tray (TrayIcon.Mark: MatTray draws it at 64 px with the state dot bottom right, the task bar
    // shows it at 16-32 px), so it is the reduced level, logo-small, not the full icon.
    write(appAssets, 'logo-64.png', await render(browser, small, 64));
    write(appAssets, 'tray-windows.ico', ico([16, 20, 24, 32].map((size) => ({ size, bytes: bySize[size] }))));
    const trayGlyph = await render(browser, tray, 44, 0.82);
    write(appAssets, 'tray-macos.png', trayGlyph);
    write(pngDir, 'thixcleaner-tray-44.png', trayGlyph);

    // The full-bleed tile with the cloud (home screen icons, maskable), as PNG in branding/png.
    for (const size of [180, 192, 512]) {
      write(pngDir, `thixcleaner-cloud-${size}.png`, await render(browser, cloud, size));
    }

    // The full logo in the size its SVG declares.
    const { width, height } = declaredSize(full);
    const fullPage = `<!doctype html><html><body style="margin:0;background:transparent">${full}</body></html>`;
    write(pngDir, 'thixcleaner-full.png', await screenshot(browser, fullPage, width, height));

    console.log('Icons written to', pngDir, appAssets);
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exit(1);
});

// Never Edge or Chrome on Windows: Playwright gives every launch a fresh profile, and each such start
// counts as a failed Windows sign-in (ten lock the account). There Playwright's own headless shell
// (npx playwright-core install chromium-headless-shell); elsewhere (CI on Linux) the channel stays as it was.
function __launchTarget(channel) {
  if (process.platform !== 'win32') return channel ? { channel } : {};
  const fs = process.getBuiltinModule('fs'), path = process.getBuiltinModule('path');
  const custom = process.env.PLAYWRIGHT_BROWSERS_PATH;
  const root = custom && custom !== '0' ? custom : path.join(process.env.LOCALAPPDATA || '', 'ms-playwright');
  const shells = fs.existsSync(root) ? fs.readdirSync(root).filter(d => d.startsWith('chromium_headless_shell-')) : [];
  shells.sort((a, b) => Number(b.split('-')[1]) - Number(a.split('-')[1]));
  for (const d of shells) {
    const exe = path.join(root, d, 'chrome-headless-shell-win64', 'chrome-headless-shell.exe');
    if (fs.existsSync(exe)) return { executablePath: exe };
  }
  throw new Error(`No Playwright headless shell under ${root}: run "npx playwright-core install chromium-headless-shell" (never Edge or Chrome on Windows).`);
}
