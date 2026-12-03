import { defineConfig } from "@playwright/test";

// End-to-end tests drive the installed Google Chrome against a headless Local Search host that
// indexes a generated synthetic corpus (see global-setup.ts).
export default defineConfig({
  testDir: "./specs",
  timeout: 60_000,
  expect: { timeout: 15_000 },
  fullyParallel: false,
  workers: 1,
  reporter: [["list"]],
  globalSetup: "./global-setup.ts",
  globalTeardown: "./global-teardown.ts",
  use: {
    channel: "chrome",
    baseURL: "http://127.0.0.1:47890",
    viewport: { width: 1440, height: 900 },
    screenshot: "only-on-failure",
    trace: "retain-on-failure",
  },
});
