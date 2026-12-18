// Renders the web app's icons, the README banner and the GitHub social
// preview from their sources, with the headless Chrome the browser tests use, so no image is
// edited by hand:
//   src/web/public/favicon.svg            the source of every icon
//   src/web/public/favicon.ico            16, 32 and 48 pixels, for browsers that ask for it
//   src/web/public/apple-touch-icon.png   180 pixels, square: the device rounds the corners
//   docs/brand/banner-{light,dark}.png    1280 by 256, from scripts/build/readme-banner.html
//   docs/brand/social-preview.png         1280 by 640, from scripts/build/social-preview.html
// Run it after changing a source, and commit what it writes.
//
// Usage: node scripts/build/brand-images.mjs
// CHROME names the browser; by default the one scripts/build/install-browser.sh
// and the dev container install.
import { execFileSync } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("../../", import.meta.url));
const chrome = process.env.CHROME ?? "/opt/chrome-headless-shell/chrome-headless-shell";
const icon = readFileSync(join(root, "src/web/public/favicon.svg"), "utf8");
const work = mkdtempSync(join(tmpdir(), "brand-"));

/** A PNG of the page, at the size given, with a transparent background where the page has none. */
function render(html, width, height) {
  const page = join(work, "page.html");
  const shot = join(work, "shot.png");
  writeFileSync(page, html);
  execFileSync(
    chrome,
    [
      "--no-sandbox",
      "--hide-scrollbars",
      "--default-background-color=00000000",
      `--window-size=${width},${height}`,
      `--screenshot=${shot}`,
      `file://${page}`,
    ],
    { stdio: "ignore" },
  );
  const png = readFileSync(shot);
  const [w, h] = [png.readUInt32BE(16), png.readUInt32BE(20)];
  if (w !== width || h !== height) throw new Error(`rendered ${w}x${h}, not ${width}x${height}`);
  return png;
}

const svgPage = (svg, size) =>
  `<!DOCTYPE html><style>html,body{margin:0;background:transparent}svg{display:block;width:${size}px;height:${size}px}</style>${svg}`;

/** An ICO file holding PNG images, as Windows Vista and every current browser read it. */
function ico(images) {
  const header = Buffer.alloc(6 + 16 * images.length);
  header.writeUInt16LE(0, 0);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(images.length, 4);
  let offset = header.length;
  images.forEach(({ size, png }, i) => {
    const entry = 6 + 16 * i;
    header.writeUInt8(size % 256, entry);
    header.writeUInt8(size % 256, entry + 1);
    header.writeUInt16LE(1, entry + 4);
    header.writeUInt16LE(32, entry + 6);
    header.writeUInt32LE(png.length, entry + 8);
    header.writeUInt32LE(offset, entry + 12);
    offset += png.length;
  });
  return Buffer.concat([header, ...images.map((i) => i.png)]);
}

try {
  const sizes = [16, 32, 48];
  writeFileSync(
    join(root, "src/web/public/favicon.ico"),
    ico(sizes.map((size) => ({ size, png: render(svgPage(icon, size), size, size) }))),
  );

  const square = icon.replace(/<rect([^>]*) rx="[^"]*"/, "<rect$1");
  writeFileSync(
    join(root, "src/web/public/apple-touch-icon.png"),
    render(svgPage(square, 180), 180, 180),
  );

  const banner = readFileSync(join(root, "scripts/build/readme-banner.html"), "utf8").replace(
    "<!-- icon -->",
    icon,
  );
  for (const theme of ["light", "dark"]) {
    const page = banner.replace('data-theme="light"', `data-theme="${theme}"`);
    writeFileSync(join(root, `docs/brand/banner-${theme}.png`), render(page, 1280, 256));
  }

  const social = readFileSync(join(root, "scripts/build/social-preview.html"), "utf8").replace(
    "<!-- icon -->",
    icon,
  );
  writeFileSync(join(root, "docs/brand/social-preview.png"), render(social, 1280, 640));
} finally {
  rmSync(work, { recursive: true, force: true });
}
