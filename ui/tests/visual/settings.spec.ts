import { expect, test } from "@playwright/test";
import type { Page } from "@playwright/test";

// The Settings page's Dictation group (slice 20) at the Hub's default size, on the mock host; see
// src/hub/mockSettings.ts for the address fixtures. The level is held still for the screenshot.
test.use({ viewport: { width: 1040, height: 680 } });

async function openSettings(page: Page, query: string, micControl: RegExp | string = /^Microphone:/): Promise<void> {
  await page.goto(`/hub.html?level=0.55&${query}`);
  await page.evaluate(() => document.fonts.ready);
  await expect(page.locator("html")).not.toHaveAttribute("data-first-paint");
  await page.getByRole("navigation", { name: "Hub" }).getByRole("button", { name: "Settings" }).click();
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Settings");
  await expect(page.getByRole("button", { name: micControl })).toBeVisible();
  // Let the screen change (DESIGN §10) and the level bars' short transition finish.
  await page.waitForTimeout(600);
}

const dictation = (page: Page) => page.getByRole("region", { name: "Dictation", exact: true });

for (const theme of ["light", "dark"] as const) {
  test(`settings dictation, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&trigger=F9`);
    await expect(page).toHaveScreenshot(`settings-${theme}.png`);
  });

  // VED-70: the shipped defaults, Left Ctrl + Left Win to talk and Left Win + Left Alt to rewrite (4.1 · 43).
  test(`settings dictation defaults, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&talk=1`);
    await expect(page).toHaveScreenshot(`settings-defaults-${theme}.png`);
  });

  // VED-74: with several keyboard layouts, 4.0's Ctrl + Shift says it also switches the language.
  test(`settings hotkey conflict, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&talk=1&languages=many&rewrite=ctrlShift`);
    await expect(dictation(page).getByText(/also switches your keyboard language/)).toBeVisible();
    await expect(dictation(page)).toHaveScreenshot(`settings-conflict-${theme}.png`);
  });

  test(`settings microphone menu, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}`);
    await page.getByRole("button", { name: /^Microphone:/ }).click();
    await expect(page.getByRole("menu", { name: "Microphone" })).toBeVisible();
    await page.waitForTimeout(400);
    await expect(page).toHaveScreenshot(`settings-mic-menu-${theme}.png`);
  });

  // The Bar key sits in More settings (4.1 · 44).
  test(`settings press a key with a hint, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}`);
    await page.getByRole("button", { name: /^More settings/ }).click();
    const tucked = page.getByRole("region", { name: "More settings: Dictation", exact: true });
    await tucked.getByRole("button", { name: "Change Bar key" }).click();
    await page.keyboard.press("a");
    await expect(tucked.getByText(/Choose a key you don't type with/)).toBeVisible();
    await expect(tucked).toHaveScreenshot(`settings-capture-${theme}.png`);
  });

  // 4.1 · 44: the level shows only after Test.
  test(`settings microphone test, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&talk=1`);
    await page.getByRole("button", { name: "Test the microphone" }).click();
    await expect(page.getByRole("button", { name: "Stop" })).toBeVisible();
    await page.waitForTimeout(400);
    await expect(page.locator("#find-microphone")).toHaveScreenshot(`settings-mic-test-${theme}.png`);
  });

  test(`settings notes, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&mics=unplugged&pasteTaken=1`);
    await expect(dictation(page)).toHaveScreenshot(`settings-notes-${theme}.png`);
  });

  test(`settings no microphone, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&mics=none&status=noMicrophone`, "No microphone found");
    await expect(dictation(page)).toHaveScreenshot(`settings-nomic-${theme}.png`);
  });
}

// 4.1 · 19: the Saved rewrites nested under the Rewrite key (the board's four), then the editor open
// on Polish in its place, as on the signed-off mockup.
for (const theme of ["light", "dark"] as const) {
  test(`settings saved rewrites, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&talk=1&rewrites=mockup`);
    await expect(page.getByRole("group", { name: "Saved rewrites" }).getByText("Dutch", { exact: true })).toBeVisible();
    await page.evaluate(() => document.getElementById("find-rewrite-key")?.scrollIntoView({ block: "start" }));
    await expect(page).toHaveScreenshot(`settings-saved-rewrites-${theme}.png`);
  });

  test(`settings saved rewrite editor, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&talk=1&rewrites=mockup`);
    await page.getByRole("button", { name: "Edit “Polish”" }).click();
    await expect(page.getByRole("button", { name: "Save rewrite" })).toBeVisible();
    await page.evaluate(() => document.getElementById("find-saved-rewrites")?.scrollIntoView({ block: "start" }));
    await page.waitForTimeout(400);
    await expect(page).toHaveScreenshot(`settings-saved-rewrite-editor-${theme}.png`);
  });
}
