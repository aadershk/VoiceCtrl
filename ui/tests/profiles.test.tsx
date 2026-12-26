import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { createBridge } from "../src/bridge/bridge";
import type { ProfileEntry } from "../src/bridge/contracts.g";
import { createMockHost } from "../src/bridge/mock";
import { Hub } from "../src/hub/Hub";
import { installProfilesMock, SAMPLE_PROFILES } from "../src/hub/mockProfiles";
import type { ProfilesScenario } from "../src/hub/mockProfiles";
import { installStyleMock } from "../src/hub/mockStyle";
import { installTranscriptionMock } from "../src/hub/mockTranscription";
import { cleanupNote, exeName, kindLayout, layoutFields, layoutNote, layoutOf, profileError, profileSummary } from "../src/hub/profileCopy";

// Two macrotasks: the mock answers a command in one, and events it raises arrive in the next.
const settle = async () => {
  await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
  await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
};

/** Apps set differently (a Profile) live on the Style screen since 4.1 · 45. */
async function openStyle(scenario: ProfilesScenario = {}) {
  const host = createMockHost();
  installStyleMock(host);
  installProfilesMock(host, scenario);
  installTranscriptionMock(host);
  const bridge = createBridge(host.transport);
  const ready = await bridge.ready();
  render(<Hub bridge={bridge} snapshot={ready} />);
  fireEvent.click(within(screen.getByRole("navigation", { name: "Hub" })).getByRole("button", { name: "Style" }));
  await settle();
  return host;
}

const card = (name: string) => within(screen.getByRole("region", { name }));
const appMenu = () => within(screen.getByRole("menu", { name: "Open apps" }));
const toast = () => screen.getByRole("status");
const choice = (group: string, option: string) => within(screen.getByRole("radiogroup", { name: group })).getByRole("radio", { name: option });
const outlook = SAMPLE_PROFILES[0] as ProfileEntry;

async function click(element: HTMLElement) {
  fireEvent.click(element);
  await settle();
}

describe("Apps set differently: words", () => {
  it("sums an app up by what differs from its kind, in plain words", () => {
    expect(profileSummary(outlook)).toBe("“Friendly but professional”");
    expect(profileSummary({ ...outlook, formatting: "none", cleanup: "verbatim", emailLayout: false })).toBe(
      "How polished: As said · Laid out as plain text · “Friendly but professional”",
    );
    expect(profileSummary({ ...outlook, style: "veryCasual", cleanup: "aggressive", instructions: "" })).toBe("Very casual · How polished: Polished");
    expect(profileSummary({ ...outlook, instructions: "" })).toBe("Same as Email");
  });

  it("reads Formatting and Email Layout as one layout, and writes it back", () => {
    expect(layoutOf({ formatting: "prose", emailLayout: true })).toBe("email");
    expect(layoutOf({ formatting: "structured", emailLayout: false })).toBe("aiPrompt");
    expect(layoutOf({ formatting: "paragraphs", emailLayout: false })).toBe("document");
    expect(layoutOf({ formatting: "none", emailLayout: false })).toBe("plain");
    // Email keeps the formatting it had: Email Layout overrides it anyway.
    expect(layoutFields("email", "prose")).toEqual({ formatting: "prose", emailLayout: true });
    expect(layoutFields("chat", "none")).toEqual({ formatting: "prose", emailLayout: false });
    expect(kindLayout("workChat")).toBe("chat");
    expect(kindLayout("other")).toBe("plain");
  });

  it("says what each choice means", () => {
    expect(cleanupNote("standard")).toBe("Same as Settings follows How polished in Settings (Clean right now).");
    expect(cleanupNote(null)).toBe("Same as Settings follows How polished in Settings.");
    expect(layoutNote("chat", "workChat")).toBe("A chat message: sentences in a paragraph, never a line each.");
    expect(layoutNote("plain", "other")).toBe("Plain text: no layout added.");
    expect(layoutNote("document", "other")).toBe("A document: paragraphs, and a heading when you say one. Apps on the Other apps card get plain text.");
  });

  it("puts each error under its field, without the word Profile", () => {
    expect(profileError("appMissing", "")).toEqual({ field: "app", message: "Choose the app to set differently." });
    expect(profileError("alreadyThere", "Slack")?.message).toBe("Slack is already set differently. Edit that one instead.");
    expect(profileError("instructionsTooLong", "x")?.field).toBe("instructions");
    expect(profileError("toneTooLong", "x")?.field).toBe("instructions");
    expect(profileError("cleanupInvalid", "x")?.field).toBeNull();
    expect(profileError("none", "x")).toBeNull();
  });

  it("shows the exe as Task Manager does", () => {
    expect(exeName("OUTLOOK")).toBe("OUTLOOK.exe");
    expect(exeName("slack.exe")).toBe("slack.exe");
  });
});

describe("Apps set differently on the Style screen", () => {
  it("shows each one on its kind's card, with what differs", async () => {
    await openStyle();

    expect(card("Work chat").getByText("Very casual · How polished: Light · “Bullet my status updates”")).toBeTruthy();
    expect(card("Email").getByText("“Friendly but professional”")).toBeTruthy();
    expect(card("AI tools and code").getByText("How polished: As said · “Technical, keep terms exact”")).toBeTruthy();
    // A card with none looks as it did before.
    expect(card("Personal chat").queryByText("Set differently")).toBeNull();
    expect(screen.queryByText(/Profile/)).toBeNull();
  });

  it("sets an open app differently", async () => {
    await openStyle();

    await click(screen.getByRole("button", { name: "Set an app differently" }));
    // It opens straight onto the open apps; ones already set differently can't be picked twice.
    expect((appMenu().getByRole("menuitem", { name: /Slack/ }) as HTMLButtonElement).disabled).toBe(true);
    await click(appMenu().getByRole("menuitem", { name: /Word/ }));
    // Word starts as a Documents app gets it, so saving it alone changes nothing.
    expect(choice("Style here", "Same as Documents").getAttribute("aria-checked")).toBe("true");
    expect(choice("How polished here", "Same as Settings").getAttribute("aria-checked")).toBe("true");
    expect(choice("Laid out as", "Document").getAttribute("aria-checked")).toBe("true");

    await click(choice("Style here", "Formal"));
    fireEvent.change(screen.getByRole("textbox", { name: "How I write here" }), { target: { value: "Short paragraphs" } });
    await click(choice("How polished here", "As said"));
    await click(choice("Laid out as", "Email"));
    await click(screen.getByRole("button", { name: "Save" }));

    expect(toast().textContent).toContain("Saved Word");
    expect(card("Documents").getByText("Formal · How polished: As said · Laid out as an email · “Short paragraphs”")).toBeTruthy();
  });

  it("starts a new app with the layout its kind gives it", async () => {
    await openStyle({ profiles: [] });

    await click(screen.getByRole("button", { name: "Set an app differently" }));
    await click(appMenu().getByRole("menuitem", { name: /Outlook/ }));
    expect(choice("Laid out as", "Email").getAttribute("aria-checked")).toBe("true");

    await click(screen.getByRole("button", { name: "Change app" }));
    await click(appMenu().getByRole("menuitem", { name: /Microsoft Teams/ }));
    expect(choice("Laid out as", "Chat").getAttribute("aria-checked")).toBe("true");
  });

  it("needs an app before it saves", async () => {
    await openStyle();

    await click(screen.getByRole("button", { name: "Set an app differently" }));
    fireEvent.keyDown(appMenu().getAllByRole("menuitem")[0] as HTMLElement, { key: "Escape" });
    await settle();
    // The choices wait for an app.
    expect(screen.queryByRole("radiogroup", { name: "Style here" })).toBeNull();
    await click(screen.getByRole("button", { name: "Save" }));

    expect(screen.getByRole("alert").textContent).toBe("Choose the app to set differently.");
    // Esc closed the menu only: the editor is still open.
    expect(screen.getByRole("button", { name: "Save" })).toBeTruthy();
  });

  it("edits one in place, and its own app stays pickable", async () => {
    await openStyle();

    await click(card("Email").getByRole("button", { name: "Edit how Outlook is set" }));
    expect(screen.getByText("OUTLOOK.exe · Email")).toBeTruthy();
    expect(screen.getByText("Same as Settings follows How polished in Settings (Clean right now).")).toBeTruthy();

    await click(screen.getByRole("button", { name: "Change app" }));
    expect((appMenu().getByRole("menuitem", { name: /Outlook/ }) as HTMLButtonElement).disabled).toBe(false);
    fireEvent.keyDown(appMenu().getAllByRole("menuitem")[0] as HTMLElement, { key: "Escape" });
    await settle();

    await click(choice("Laid out as", "Document"));
    await click(screen.getByRole("button", { name: "Save" }));

    expect(card("Email").getByText("Laid out as a document · “Friendly but professional”")).toBeTruthy();
  });

  it("gives one app its own Style, or the card's again", async () => {
    await openStyle();

    await click(card("Work chat").getByRole("button", { name: "Edit how Slack is set" }));
    expect(choice("Style here", "Very casual").getAttribute("aria-checked")).toBe("true");
    expect(screen.getByText("Same as Work chat follows its card above.")).toBeTruthy();
    expect((screen.getByRole("textbox", { name: "How I write here" }) as HTMLInputElement).value).toBe("Bullet my status updates");

    await click(choice("Style here", "Same as Work chat"));
    await click(screen.getByRole("button", { name: "Save" }));

    expect(card("Work chat").getByText("How polished: Light · “Bullet my status updates”")).toBeTruthy();
  });

  it("keeps the words of an AI tool as said, unless it is given a Style", async () => {
    await openStyle();

    await click(card("AI tools and code").getByRole("button", { name: "Edit how Visual Studio Code is set" }));

    expect(choice("Style here", "Same as AI tools and code").getAttribute("aria-checked")).toBe("true");
    expect(screen.getByText("Same as AI tools and code keeps your words and capitals as said.")).toBeTruthy();
  });

  it("puts a note that is too long under its field", async () => {
    await openStyle();

    await click(card("Email").getByRole("button", { name: "Edit how Outlook is set" }));
    fireEvent.change(screen.getByRole("textbox", { name: "How I write here" }), { target: { value: "x".repeat(201) } });
    await click(screen.getByRole("button", { name: "Save" }));

    expect(screen.getByRole("alert").textContent).toBe("Keep it to 200 characters or fewer.");
  });

  it("removes one, and Undo puts it back", async () => {
    await openStyle();

    await click(card("Work chat").getByRole("button", { name: "Edit how Slack is set" }));
    await click(screen.getByRole("button", { name: "Remove" }));

    expect(toast().textContent).toContain("Slack follows Work chat again");
    expect(card("Work chat").queryByText("Set differently")).toBeNull();

    await click(within(toast()).getByRole("button", { name: "Undo" }));

    expect(card("Work chat").getByText("Very casual · How polished: Light · “Bullet my status updates”")).toBeTruthy();
  });

  it("offers no Remove while adding", async () => {
    await openStyle();

    await click(screen.getByRole("button", { name: "Set an app differently" }));

    expect(screen.queryByRole("button", { name: "Remove" })).toBeNull();
  });
});
