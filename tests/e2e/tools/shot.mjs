// Dev helper: drive the installed Google Chrome and capture screenshots / run small scripted flows.
// Usage: node tests/e2e/tools/shot.mjs <url> <out.png> [--w 1440] [--h 900] [--dark] [--wait 800]
//        [--type "query"] [--press Enter] [--click "css"] [--full]
import { chromium } from "@playwright/test";

const args = process.argv.slice(2);
const url = args[0];
const out = args[1];
const opt = (name, def) => {
  const i = args.indexOf(`--${name}`);
  return i >= 0 ? args[i + 1] : def;
};
const flag = (name) => args.includes(`--${name}`);
const steps = [];
for (let i = 2; i < args.length; i++) {
  if (["--type", "--press", "--click", "--hover", "--sleep", "--fill"].includes(args[i])) steps.push([args[i].slice(2), args[i + 1]]);
}

const browser = await chromium.launch({ channel: "chrome", headless: !flag("headed") });
const context = await browser.newContext({
  viewport: { width: Number(opt("w", 1440)), height: Number(opt("h", 900)) },
  colorScheme: flag("dark") ? "dark" : "light",
  deviceScaleFactor: Number(opt("scale", 1)),
});
const page = await context.newPage();
const logs = [];
page.on("console", (m) => logs.push(`[${m.type()}] ${m.text()}`));
page.on("pageerror", (e) => logs.push(`[pageerror] ${e.message}`));
await page.goto(url, { waitUntil: "networkidle" });
for (const [kind, value] of steps) {
  if (kind === "type") await page.keyboard.type(value, { delay: 15 });
  else if (kind === "fill") {
    const [sel, text] = value.split("=>");
    await page.fill(sel, text);
  } else if (kind === "press") await page.keyboard.press(value);
  else if (kind === "click") await page.click(value);
  else if (kind === "hover") await page.hover(value);
  else if (kind === "sleep") await page.waitForTimeout(Number(value));
}
await page.waitForTimeout(Number(opt("wait", 800)));
await page.screenshot({ path: out, fullPage: flag("full") });
if (logs.length) console.log(logs.join("\n"));
console.log(`saved ${out}`);
await browser.close();
