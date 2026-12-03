import { expect, test, type Page } from "@playwright/test";

const TOKEN = "e2e-token";
const login = (page: Page, next = "/") => page.goto(`/auth?t=${TOKEN}&next=${encodeURIComponent(next)}`);
const hasImageAi = async (page: Page) => (await (await page.request.get("/api/status")).json()).ai.imageSearch as boolean;

test("home shows greeting, examples and indexed count", async ({ page }) => {
  await login(page);
  await expect(page.getByRole("heading", { level: 1 })).toBeVisible();
  await expect(page.getByText(/files indexed/)).toBeVisible();
  await expect(page.getByRole("button", { name: /two adults holding a baby/ })).toBeVisible();
});

test("keyword search finds a document by content with highlights", async ({ page }) => {
  await login(page, "/search?q=consulting");
  const row = page.getByRole("option").filter({ hasText: "invoice-2019.txt" });
  await expect(row).toBeVisible();
  await expect(row.locator("mark").first()).toHaveText(/consulting/i);
});

test("chinese text search uses bigram matching", async ({ page }) => {
  await login(page, "/search?q=合同");
  await expect(page.getByRole("option").filter({ hasText: "invoice-2019.txt" })).toBeVisible();
});

test("natural language request shows interpretation chips", async ({ page }) => {
  await login(page, "/search?q=" + encodeURIComponent("help me find an image of a green triangle"));
  await expect(page.getByText("Images", { exact: true }).first()).toBeVisible();
  await expect(page.getByText("“a green triangle”")).toBeVisible();
  if (await hasImageAi(page)) {
    await expect(page.locator("button[title='green_triangle.png']").first()).toBeVisible();
  }
});

test("removing a chip relaxes the search", async ({ page }) => {
  await login(page, "/search?q=" + encodeURIComponent("pdf about calcium imaging"));
  await expect(page.getByRole("option").filter({ hasText: "calcium-report.pdf" })).toBeVisible();
  await page.getByRole("button", { name: "Remove .pdf" }).click();
  await expect(page).toHaveURL(/drop=extension/);
  await expect(page.getByRole("option").filter({ hasText: "neuro-notes.md" })).toBeVisible();
});

test("selecting a document opens the preview pane with highlighted text", async ({ page }) => {
  await login(page, "/search?q=apple");
  await page.getByRole("option").filter({ hasText: "recipe.html" }).click();
  const pane = page.locator("aside").filter({ hasText: "Show in folder" });
  await expect(pane).toBeVisible();
  await expect(pane.locator("mark").first()).toHaveText(/apple/i);
  await expect(pane).not.toContainText("alert(1)");
});

test("deeply nested long paths are indexed", async ({ page }) => {
  await login(page, "/search?q=telescopes");
  await expect(page.getByRole("option").filter({ hasText: "deep-file.txt" })).toBeVisible();
});

test("photos page shows thumbnails and the lightbox navigates", async ({ page }) => {
  await login(page, "/photos");
  const tiles = page.locator("main, div").locator("button[title$='.png']");
  await expect(tiles.first()).toBeVisible();
  await tiles.first().click();
  const dialog = page.getByRole("dialog");
  await expect(dialog).toBeVisible();
  const counter = dialog.getByText(/^1 \/ \d+/);
  await expect(counter).toBeVisible();
  await page.keyboard.press("ArrowRight");
  await expect(dialog.getByText(/^2 \/ \d+/)).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(dialog).toBeHidden();
});

test("indexing page lists the folder and stage cards", async ({ page }) => {
  await login(page, "/indexing");
  await expect(page.getByText("Files found")).toBeVisible();
  await expect(page.getByText("corpus", { exact: true })).toBeVisible();
  await expect(page.getByRole("radio", { name: "Balanced" })).toHaveAttribute("aria-checked", "true");
});

test("settings shows AI models and toggles", async ({ page }) => {
  await login(page, "/settings");
  await expect(page.getByText("Image understanding (SigLIP 2)")).toBeVisible();
  await expect(page.getByText("Document understanding (multilingual E5)")).toBeVisible();
  await expect(page.getByText(/Recognize text in images/)).toBeVisible();
});

test("command palette opens with Ctrl+K and navigates", async ({ page }) => {
  await login(page);
  await page.keyboard.press("Control+k");
  await page.getByPlaceholder("Search…").fill("Photos");
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(/\/photos$/);
});

test("api rejects requests without a session and cross-site writes", async ({ request, playwright }) => {
  const anon = await playwright.request.newContext({ baseURL: "http://127.0.0.1:47890" });
  expect((await anon.get("/api/status")).status()).toBe(401);
  expect((await anon.get("/api/health")).status()).toBe(200);
  const forged = await request.post("/api/index/pause", { headers: { Origin: "https://evil.example" } });
  expect(forged.status()).toBe(403);
  const noHeader = await request.post("/api/index/pause");
  expect(noHeader.status()).toBe(403);
  const badHost = await anon.get("/api/health", { headers: { Host: "evil.example:47890" } });
  expect(badHost.status()).toBe(421);
  await anon.dispose();
});
