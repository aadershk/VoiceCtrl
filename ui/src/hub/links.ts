/**
 * The public repo's pages the Hub links to. The host opens github.com links in the browser
 * (WebSurface's external hosts) and never inside the app.
 */
export const GITHUB_URL = "https://github.com/aadershk/VoiceCtrl";

export const GITHUB_ISSUES_URL = `${GITHUB_URL}/issues/new`;

/** The release notes for one version, e.g. `…/releases/tag/v4.0.0`. A release candidate
 * (`4.1.0-rc.1`) is built in the private repo and has no public tag, so it gets the release list. */
export function releaseUrl(version: string): string {
  return version.includes("-") ? `${GITHUB_URL}/releases` : `${GITHUB_URL}/releases/tag/v${version}`;
}

export function openLink(url: string): void {
  window.open(url, "_blank", "noopener");
}
