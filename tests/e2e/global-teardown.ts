import { readFileSync, rmSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = fileURLToPath(new URL(".", import.meta.url));

export default async function globalTeardown() {
  try {
    const info = JSON.parse(readFileSync(join(__dirname, ".host.json"), "utf8"));
    try {
      process.kill(info.pid);
    } catch {
      /* already gone */
    }
    await new Promise((r) => setTimeout(r, 1000));
    rmSync(info.work, { recursive: true, force: true, maxRetries: 3 });
  } catch {
    /* nothing to clean */
  }
}
