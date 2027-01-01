// Writes each built script and style compressed beside it, as name.br, at Brotli's best level. That level is too slow to
// use on each request, and a phone on a slow network gets the page sooner (DSN-04). The server sends these files
// (src/BreakingB.Api/Hosting/Compressed.cs).
import { readdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { brotliCompressSync, constants } from "node:zlib";

const built = join(import.meta.dirname, "dist/web/browser");
for (const name of readdirSync(built, { recursive: true }).filter((file) =>
  /\.(js|css)$/.test(file),
)) {
  const file = readFileSync(join(built, name));
  const params = {
    [constants.BROTLI_PARAM_MODE]: constants.BROTLI_MODE_TEXT,
    [constants.BROTLI_PARAM_QUALITY]: constants.BROTLI_MAX_QUALITY,
    [constants.BROTLI_PARAM_SIZE_HINT]: file.length,
  };
  writeFileSync(join(built, `${name}.br`), brotliCompressSync(file, { params }));
}
