import { expect, test } from "@playwright/test";
import type { Page } from "@playwright/test";

// Every state of the approved C · Split board (research 13), in Light and Dark, reached by
// clicking through the page on the mock host. The screens the owner signs off become these baselines.

const KEY = "AIzaSyB7Qk2mL0pX4vT9sW1cE8rN6yH3f9a";

async function toKey(page: Page) {
  // Offline is preselected (4.1 · 43), so Online is one click away.
  await page.getByRole("radio", { name: /Online/ }).click();
  await page.getByRole("button", { name: "Continue" }).click();
  await page.getByText("Choose your Online provider").waitFor();
}

async function toModel(page: Page) {
  await page.getByRole("radio", { name: /Offline/ }).click();
  await page.getByRole("button", { name: "Continue" }).click();
  await page.getByText("Getting the offline model").waitFor();
}

async function submitKey(page: Page, key: string) {
  await page.getByLabel("Paste it here").fill(key);
  await page.getByRole("button", { name: "Continue" }).click();
}

/** Try it out (4.1 · 25) comes before the last step; Skip passes it. */
async function pastTry(page: Page) {
  await page.getByText("Say hello").waitFor();
  await page.getByRole("button", { name: "Skip", exact: true }).click();
  await page.getByText("You're all set").waitFor();
}

/** Offline with the model in, on to Try it out. */
async function toTry(page: Page) {
  await toModel(page);
  await page.getByText("Installed").waitFor();
  await page.getByRole("button", { name: "Continue" }).click();
  await page.getByText("Say hello").waitFor();
}

const states: Record<string, { query: string; go: (page: Page) => Promise<void> }> = {
  mode: { query: "", go: async () => undefined },
  key: { query: "", go: toKey },
  "key-checking": {
    query: "checkDelay=600000",
    go: async (page) => {
      await toKey(page);
      await submitKey(page, KEY);
      await page.getByText("Checking the key").waitFor();
    },
  },
  "key-works": {
    query: "key=works&checkDelay=0",
    go: async (page) => {
      await page.clock.install();
      await toKey(page);
      await page.getByRole("button", { name: "Open AI Studio" }).click();
      await submitKey(page, KEY);
      await page.getByText("The key works").waitFor();
    },
  },
  "key-bad": {
    query: "key=didNotWork&checkDelay=0",
    go: async (page) => {
      await toKey(page);
      await submitKey(page, "AIzaSyB-3f9a");
      await page.getByRole("button", { name: "Use it anyway" }).waitFor();
    },
  },
  "key-no-internet": {
    query: "key=notChecked&checkDelay=0",
    go: async (page) => {
      await toKey(page);
      await submitKey(page, KEY);
      await page.getByRole("button", { name: "Use it anyway" }).waitFor();
    },
  },
  download: {
    query: "download=hold:312",
    go: async (page) => {
      await toModel(page);
      await page.getByText("312 of 632 MB").waitFor();
    },
  },
  "download-failed": {
    query: "download=fail:322",
    go: async (page) => {
      await toModel(page);
      await page.getByRole("button", { name: "Try again" }).waitFor();
    },
  },
  "download-done": {
    query: "download=done",
    go: async (page) => {
      await toModel(page);
      await page.getByText("Installed").waitFor();
    },
  },
  // 4.1 · 25, Try it out: the mic test waits for a voice, offers the mic list after the silence,
  // and the try shows what was typed. The level is held still so the bars shoot the same each time.
  "try-listening": {
    query: "download=done&level=0",
    go: async (page) => {
      await page.clock.install();
      await toTry(page);
      await page.getByText("Listening…").waitFor();
    },
  },
  "try-heard": {
    query: "download=done&level=0.55",
    go: async (page) => {
      await toTry(page);
      await page.getByText("We can hear you").waitFor();
    },
  },
  "try-silent": {
    query: "download=done&level=0",
    go: async (page) => {
      await page.clock.install();
      await toTry(page);
      await page.clock.runFor(5000);
      await page.getByText("We can't hear you. Try another microphone:").waitFor();
    },
  },
  try: {
    query: "download=done&level=0.55",
    go: async (page) => {
      await toTry(page);
      await page.getByText("We can hear you").waitFor();
      await page.getByRole("button", { name: "Continue" }).click();
      await page.getByText("Hold these keys, say this, then let go:").waitFor();
    },
  },
  "try-done": {
    query: "download=done&level=0.55&tried=auto",
    go: async (page) => {
      await toTry(page);
      await page.getByText(/That's it/).waitFor();
    },
  },
  ready: {
    query: "key=works&checkDelay=0",
    go: async (page) => {
      await toKey(page);
      await submitKey(page, KEY);
      await pastTry(page);
    },
  },
  // VED-70: changing a hold on the hotkey step. A refused combination shows its hint in the row
  // while listening; a saved Ctrl + Shift shows the language-switch warning.
  "ready-listening": {
    query: "key=works&checkDelay=0",
    go: async (page) => {
      await toKey(page);
      await submitKey(page, KEY);
      await pastTry(page);
      await page.getByRole("button", { name: "Change talk keys" }).click();
      await page.keyboard.down("Meta");
      await page.keyboard.down("l");
      await page.keyboard.up("l");
      await page.keyboard.up("Meta");
      await page.getByText("Windows uses that combination itself. Choose another.").waitFor();
    },
  },
  "ready-warning": {
    query: "key=works&checkDelay=0",
    go: async (page) => {
      await toKey(page);
      await submitKey(page, KEY);
      await pastTry(page);
      await page.getByRole("button", { name: "Change talk keys" }).click();
      await page.keyboard.down("Control");
      await page.keyboard.down("Shift");
      await page.keyboard.up("Shift");
      await page.keyboard.up("Control");
      await page.getByText(/Windows may switch the input language/).waitFor();
    },
  },
  // VED-74: several keyboard layouts are installed and the Rewrite keys are 4.0's Ctrl + Shift, so
  // the row says they also switch the language. A notice in the row, not a blocker. The 4.1 default
  // (Win + Alt) never warns (4.1 · 43).
  "ready-language-conflict": {
    query: "key=works&checkDelay=0&languages=many&rewrite=ctrlShift",
    go: async (page) => {
      await toKey(page);
      await submitKey(page, KEY);
      await pastTry(page);
      await page.getByText(/also switches your keyboard language/).waitFor();
    },
  },
  "ready-key-skipped": {
    query: "",
    go: async (page) => {
      await toKey(page);
      await page.getByRole("button", { name: "Skip for now" }).click();
      await pastTry(page);
    },
  },
  "ready-model-skipped": {
    query: "download=hold:100",
    go: async (page) => {
      await toModel(page);
      await page.getByRole("button", { name: "Skip for now" }).click();
      await pastTry(page);
    },
  },
};

test.use({ viewport: { width: 900, height: 620 } });

for (const theme of ["light", "dark"] as const) {
  for (const [name, state] of Object.entries(states)) {
    test(`setup ${name}, ${theme}`, async ({ page }) => {
      // AI Studio would open a browser tab; the host does that in the app.
      await page.addInitScript(() => {
        window.open = () => null;
      });
      await page.goto(`/setup.html?theme=${theme}&${state.query}`);
      await page.evaluate(() => document.fonts.ready);
      await expect(page.locator("html")).not.toHaveAttribute("data-first-paint");
      await state.go(page);
      await expect(page).toHaveScreenshot(`setup-${name}-${theme}.png`);
    });
  }
}
