import { expect, test } from "@playwright/test";
import type { Page } from "@playwright/test";

// The Settings page's Transcription group (slice 22) at the Hub's default size, on the mock host;
// see src/hub/mockTranscription.ts for the address fixtures. Downloads are held still.
test.use({ viewport: { width: 1040, height: 900 } });

async function openSettings(page: Page, query: string): Promise<void> {
  await page.goto(`/hub.html?level=0.55&step=100000&${query}`);
  await page.evaluate(() => document.fonts.ready);
  await expect(page.locator("html")).not.toHaveAttribute("data-first-paint");
  await page.getByRole("navigation", { name: "Hub" }).getByRole("button", { name: "Settings" }).click();
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Settings");
  await expect(page.getByRole("radio", { name: "Auto" })).toBeVisible();
  // Let the screen change (DESIGN §10) finish.
  await page.waitForTimeout(600);
}

const transcription = (page: Page) => page.getByRole("region", { name: "Online and Offline" });

for (const theme of ["light", "dark"] as const) {
  test(`transcription, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&key=works`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-${theme}.png`);
  });

  test(`transcription, no key and Online, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&key=none&mode=online`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-nokey-${theme}.png`);
  });

  test(`transcription, key editing, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&key=works`);
    await page.getByRole("button", { name: "Change Gemini API key" }).click();
    await page.getByLabel("Gemini API key").fill("AIzaSyD-1234567890abcdef");
    await expect(transcription(page)).toHaveScreenshot(`transcription-key-editing-${theme}.png`);
  });

  test(`transcription, key refused, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&key=works`);
    await page.getByRole("button", { name: "Change Gemini API key" }).click();
    await page.getByLabel("Gemini API key").fill("AIzaTypo");
    await page.getByRole("button", { name: "Save" }).click();
    await expect(page.getByRole("status").filter({ hasText: "That key didn't work · Try another" })).toBeVisible();
    await expect(transcription(page)).toHaveScreenshot(`transcription-key-refused-${theme}.png`);
  });

  test(`transcription, saved key Gemini refused later, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&key=rejected`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-key-rejected-${theme}.png`);
  });

  test(`transcription, pack menu, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}`);
    await page.getByRole("button", { name: /^Offline language pack:/ }).click();
    await expect(page.getByRole("menu", { name: "Offline language pack" })).toBeVisible();
    await page.waitForTimeout(400);
    await expect(page).toHaveScreenshot(`transcription-pack-menu-${theme}.png`);
  });

  test(`transcription, pack downloading, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&dl=allLanguages:0.4&pack=none`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-pack-downloading-${theme}.png`);
  });

  test(`transcription, pack download stopped, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&dlFailed=european:0.3`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-pack-stopped-${theme}.png`);
  });

  test(`transcription, pack installed, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&pack=european&cleanup=verbatim&mode=offline`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-pack-installed-${theme}.png`);
  });

  // 4.1 · 35: a 4.0 install still running its English model is offered the new one, which then
  // downloads while the old one keeps working.
  test(`transcription, speech model offer, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&speechOffer=1`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-speech-offer-${theme}.png`);
  });

  test(`transcription, new English model downloading, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&dl=none:0.4`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-speech-upgrading-${theme}.png`);
  });
}

// How polished (4.1 · 44): the one cleanup row, its menu with this PC's waits, and the line under it
// in each state it can be in.
for (const theme of ["light", "dark"] as const) {
  test(`transcription, How polished menu, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&smart=on&mode=offline`);
    await page.getByRole("button", { name: /^How polished:/ }).click();
    await expect(page.getByRole("menu", { name: "How polished" })).toBeVisible();
    await page.waitForTimeout(400);
    await expect(page).toHaveScreenshot(`transcription-polished-menu-${theme}.png`);
  });

  test(`transcription, How polished download question, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&smart=off&mode=offline`);
    await page.getByRole("button", { name: /^How polished:/ }).click();
    await page.getByRole("menuitem", { name: /^Polished/ }).click();
    await expect(page.getByRole("dialog", { name: "Download the cleanup model?" })).toBeVisible();
    await page.waitForTimeout(400);
    await expect(page).toHaveScreenshot(`transcription-polished-download-${theme}.png`);
  });

  test(`transcription, How polished tidied on this PC, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&smart=on&mode=offline`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-smart-installed-${theme}.png`);
  });

  test(`transcription, How polished As said, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&smart=on&cleanup=verbatim&mode=offline`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-polished-as-said-${theme}.png`);
  });

  test(`transcription, How polished downloading, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&smartDl=0.4`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-smart-downloading-${theme}.png`);
  });

  test(`transcription, How polished download stopped, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&smartDlFailed=0.3`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-smart-stopped-${theme}.png`);
  });

  // A settings file with Smart cleanup off keeps it off; the line offers Turn on.
  test(`transcription, How polished cleanup off, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&smart=off`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-smart-off-${theme}.png`);
  });

  // 4.1 · 17: a PC where long Dictations get the lighter cleanup says so for good.
  test(`transcription, How polished lighter long Dictations, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&smart=on&smartLighter=1&mode=offline`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-smart-lighter-${theme}.png`);
  });

  // 4.1 · 79: Better still cleans while Standard downloads in its place.
  test(`transcription, How polished moving to Standard, ${theme}`, async ({ page }) => {
    await openSettings(page, `theme=${theme}&smart=retired&mode=offline`);
    await expect(transcription(page)).toHaveScreenshot(`transcription-smart-moving-${theme}.png`);
  });
}
