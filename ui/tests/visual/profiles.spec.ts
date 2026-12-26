import { expect, test } from "@playwright/test";
import type { Page } from "@playwright/test";

// Apps set differently (Profiles, research 10) on the Style screen since 4.1 · 45, owner's look A:
// each shows inside its kind's card. Mock host at the Hub's default size; see
// src/hub/mockProfiles.ts for the fixtures. Baselines are the screens the owner signed off.
test.use({ viewport: { width: 1040, height: 680 } });

async function openStyle(page: Page, query: string): Promise<void> {
  await page.goto(`/hub.html?${query}`);
  await page.evaluate(() => document.fonts.ready);
  await expect(page.locator("html")).not.toHaveAttribute("data-first-paint");
  await page.getByRole("navigation", { name: "Hub" }).getByRole("button", { name: "Style" }).click();
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Style");
  await expect(page.getByRole("region", { name: "Work chat" }).getByText("Set differently")).toBeVisible();
  // Moves the pointer off the sidebar, so no hover state is caught.
  await page.mouse.move(1000, 660);
}

for (const theme of ["light", "dark"] as const) {
  test(`apps set differently, whole page, ${theme}`, async ({ page }) => {
    await page.setViewportSize({ width: 1040, height: 2600 });
    await openStyle(page, `theme=${theme}`);
    await page.mouse.move(1000, 2580);
    await expect(page).toHaveScreenshot(`set-apart-${theme}.png`);
  });

  test(`apps set differently, editor, ${theme}`, async ({ page }) => {
    await page.setViewportSize({ width: 1040, height: 1700 });
    await openStyle(page, `theme=${theme}`);
    await page.getByRole("button", { name: "Edit how Slack is set" }).click();
    await expect(page.getByRole("button", { name: "Save" })).toBeVisible();
    await page.mouse.move(1000, 1680);
    await expect(page).toHaveScreenshot(`set-apart-editor-${theme}.png`);
  });

  test(`apps set differently, add, app menu, ${theme}`, async ({ page }) => {
    await openStyle(page, `theme=${theme}`);
    await page.getByRole("button", { name: "Set an app differently" }).click();
    await expect(page.getByRole("menu", { name: "Open apps" })).toBeVisible();
    await expect(page).toHaveScreenshot(`set-apart-add-menu-${theme}.png`);
  });
}
