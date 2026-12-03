import { spawn } from "node:child_process";
import { existsSync, mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = fileURLToPath(new URL(".", import.meta.url));
import { makeFixtures } from "./fixtures/make-fixtures.mjs";

const PORT = 47890;
export const BASE = `http://127.0.0.1:${PORT}`;
export const TOKEN = "e2e-token";

async function waitFor(fn: () => Promise<boolean>, timeoutMs: number, what: string) {
  const end = Date.now() + timeoutMs;
  while (Date.now() < end) {
    try {
      if (await fn()) return;
    } catch {
      /* not ready */
    }
    await new Promise((r) => setTimeout(r, 500));
  }
  throw new Error(`Timed out waiting for ${what}`);
}

export default async function globalSetup() {
  const repo = resolve(__dirname, "..", "..");
  const exe = [
    join(repo, "src/LocalSearch.App/bin/Debug/net10.0-windows10.0.19041.0/LocalSearch.exe"),
    join(repo, "src/LocalSearch.App/bin/Release/net10.0-windows10.0.19041.0/LocalSearch.exe"),
  ].find(existsSync);
  if (!exe) throw new Error("Build the app first (dotnet build).");

  const work = mkdtempSync(join(tmpdir(), "ls-e2e-"));
  const corpus = join(work, "corpus");
  makeFixtures(corpus);
  const env = {
    ...process.env,
    LOCALSEARCH_HOME: join(work, "data"),
    LOCALSEARCH_PORT: String(PORT),
    LOCALSEARCH_DEV: "1",
    LOCALSEARCH_NO_WINDOW: "1",
    LOCALSEARCH_DEV_TOKEN: TOKEN,
  };
  const child = spawn(exe, [], { env, stdio: "ignore", detached: false });
  writeFileSync(join(__dirname, ".host.json"), JSON.stringify({ pid: child.pid, work, corpus }));

  await waitFor(async () => (await fetch(`${BASE}/api/health`)).ok, 30_000, "host");
  const auth = await fetch(`${BASE}/auth?t=${TOKEN}`, { redirect: "manual" });
  const cookie = auth.headers.get("set-cookie")!.split(";")[0]!;
  const headers = { cookie, "X-LocalSearch": "1", "Content-Type": "application/json" };
  const settings = await (await fetch(`${BASE}/api/settings`, { headers })).json();
  await fetch(`${BASE}/api/settings`, { method: "PUT", headers, body: JSON.stringify({ ...settings, onboardingDone: true }) });
  await fetch(`${BASE}/api/roots`, { method: "POST", headers, body: JSON.stringify({ path: corpus }) });
  await waitFor(
    async () => {
      const s = await (await fetch(`${BASE}/api/status`, { headers })).json();
      const pending =
        s.stages.thumb.pending + s.stages.text.pending + s.stages.ocr.pending +
        (s.ai.imageSearch ? s.stages.embed.pending : 0) + (s.ai.documentSearch ? s.stages.textvec.pending : 0);
      return s.items >= 10 && pending === 0 && !s.indexing.scanning;
    },
    120_000,
    "indexing",
  );
}
