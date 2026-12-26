/**
 * The words for an app set differently on the Style screen (a Profile; 4.1 · 45), kept apart from
 * the screen so the tests can pin them. Plain words only: the stored names are Core's (formatting
 * structured, prose, paragraphs or none plus Email Layout; cleanup default, verbatim, light,
 * standard or aggressive), and the screen never shows them.
 */
import type { AppKind, ProfileEditError, ProfileEntry } from "../bridge/contracts.g";
import type { Option } from "../design/components";
import { KIND_LABELS, STYLE_OPTIONS, styleLabel } from "./styleCopy";

export const CLEANUP_OPTIONS: readonly Option<string>[] = [
  { value: "default", label: "Same as Settings" },
  { value: "verbatim", label: "As said" },
  { value: "light", label: "Light" },
  { value: "standard", label: "Clean" },
  { value: "aggressive", label: "Polished" },
];

/** "Clean" for a stored level, as Settings' How polished names it. */
export function cleanupLabel(level: string): string {
  return CLEANUP_OPTIONS.find((o) => o.value === level && o.value !== "default")?.label ?? "Clean";
}

/** The Style choice: "Same as Work chat" (stored empty), then the four Styles. */
export function styleOptions(kind: AppKind): Option<string>[] {
  return [{ value: "", label: `Same as ${KIND_LABELS[kind]}` }, ...STYLE_OPTIONS];
}

/** How the text is laid out: Email Layout and the four formattings, as one choice. */
export type Layout = "email" | "document" | "chat" | "aiPrompt" | "plain";

export const LAYOUT_OPTIONS: readonly Option<Layout>[] = [
  { value: "email", label: "Email" },
  { value: "document", label: "Document" },
  { value: "chat", label: "Chat" },
  { value: "aiPrompt", label: "AI prompt" },
  { value: "plain", label: "Plain" },
];

const LAYOUT_NAMES: Record<Layout, string> = {
  email: "an email",
  document: "a document",
  chat: "a chat message",
  aiPrompt: "an AI prompt",
  plain: "plain text",
};

const LAYOUT_DETAIL: Record<Layout, string> = {
  email: "greeting, paragraphs, sign-off",
  document: "paragraphs, and a heading when you say one",
  chat: "sentences in a paragraph, never a line each",
  aiPrompt: "lists wherever you list things",
  plain: "no layout added",
};

const FORMATTING_LAYOUT: Record<string, Layout> = { structured: "aiPrompt", prose: "chat", paragraphs: "document", none: "plain" };
const LAYOUT_FORMATTING: Record<Exclude<Layout, "email">, string> = { aiPrompt: "structured", chat: "prose", document: "paragraphs", plain: "none" };

/** The layout a Profile gives its app. Email Layout wins over the formatting, as in Core's prompt. */
export function layoutOf(profile: Pick<ProfileEntry, "formatting" | "emailLayout">): Layout {
  return profile.emailLayout ? "email" : (FORMATTING_LAYOUT[profile.formatting] ?? "plain");
}

/** The stored fields for a layout. Email keeps the formatting it had, which Email Layout overrides. */
export function layoutFields(layout: Layout, formatting: string): Pick<ProfileEntry, "formatting" | "emailLayout"> {
  return layout === "email" ? { formatting, emailLayout: true } : { formatting: LAYOUT_FORMATTING[layout], emailLayout: false };
}

/** What every app of a kind gets without a Profile (Core's FormattingHintMapper and Email Layout). */
export function kindLayout(kind: AppKind): Layout {
  switch (kind) {
    case "email":
      return "email";
    case "document":
      return "document";
    case "personalChat":
    case "workChat":
      return "chat";
    case "aiPrompt":
      return "aiPrompt";
    default:
      return "plain";
  }
}

/** Under the Style choice: what "Same as" means for this app. */
export function styleNote(kind: AppKind): string {
  return kind === "aiPrompt"
    ? "Same as AI tools and code keeps your words and capitals as said."
    : `Same as ${KIND_LABELS[kind]} follows its card above.`;
}

/** Under How polished: what "Same as Settings" is right now. */
export function cleanupNote(defaultCleanup: string | null): string {
  const now = defaultCleanup ? ` (${cleanupLabel(defaultCleanup)} right now)` : "";
  return `Same as Settings follows How polished in Settings${now}.`;
}

/** Under the layout choice: what the chosen one does, and what the app's kind gets otherwise. */
export function layoutNote(layout: Layout, kind: AppKind): string {
  const name = LAYOUT_NAMES[layout];
  const said = `${name.charAt(0).toUpperCase()}${name.slice(1)}: ${LAYOUT_DETAIL[layout]}.`;
  const own = kindLayout(kind);
  return layout === own ? said : `${said} Apps on the ${KIND_LABELS[kind]} card get ${LAYOUT_NAMES[own]}.`;
}

export const INSTRUCTIONS_PLACEHOLDER = "e.g. keep it to one line, or bullet my updates";

/** A row's second line: only what differs from the app's kind, in plain words. */
export function profileSummary(profile: ProfileEntry): string {
  const layout = layoutOf(profile);
  const parts = [
    styleLabel(profile.style),
    profile.cleanup === "default" ? "" : `How polished: ${cleanupLabel(profile.cleanup)}`,
    layout === kindLayout(profile.kind) ? "" : `Laid out as ${LAYOUT_NAMES[layout]}`,
    profile.instructions.trim() ? `“${profile.instructions.trim()}”` : "",
  ].filter((part) => part.length > 0);
  return parts.length > 0 ? parts.join(" · ") : `Same as ${KIND_LABELS[profile.kind]}`;
}

export type ProfileField = "app" | "instructions";

/** Where the error shows, and what it says; null for none. An error with no field is a toast. */
export function profileError(error: ProfileEditError, appName: string): { field: ProfileField | null; message: string } | null {
  switch (error) {
    case "none":
      return null;
    case "appMissing":
      return { field: "app", message: "Choose the app to set differently." };
    case "alreadyThere":
      return { field: "app", message: `${appName} is already set differently. Edit that one instead.` };
    case "full":
      return { field: "app", message: "100 apps are set differently, the most VoiceCtrl keeps. Remove one to add another." };
    case "toneTooLong":
    case "instructionsTooLong":
      return { field: "instructions", message: "Keep it to 200 characters or fewer." };
    default:
      return { field: null, message: "That couldn't be saved. Try again." };
  }
}

/** The exe under the app's name, as Task Manager's Details tab shows it. */
export function exeName(processName: string): string {
  return processName.toLowerCase().endsWith(".exe") ? processName : `${processName}.exe`;
}
