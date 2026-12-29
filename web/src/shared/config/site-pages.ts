import { normalizeLanguage } from "@/i18n/language";

/** The public pages beside the companion: plain HTML files, web/about.html and web/privacy.html. */
export type SitePage = "about" | "privacy";

export function sitePageAddress(page: SitePage, language: string | undefined) {
  return normalizeLanguage(language) === "ko" ? `/ko/${page}` : `/${page}`;
}
