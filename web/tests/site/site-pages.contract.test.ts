import { describe, expect, test } from "bun:test";

import { sitePageAddress } from "@/shared/config/site-pages";

const root = new URL("../../", import.meta.url);
const read = (path: string) => Bun.file(new URL(path, root)).text();

/** YouTube's and Google's rules ask for each of these in the policy of an app that uploads videos. */
const requiredInPolicy = [
  "https://www.youtube.com/t/terms",
  "https://www.google.com/policies/privacy",
  "https://security.google.com/settings/security/permissions",
  "https://developers.google.com/terms/api-services-user-data-policy",
  "mailto:impl1113.dev@gmail.com",
];

describe("public pages", () => {
  test.each(["en", "ko"])("the %s privacy policy says what YouTube asks for", async (language) => {
    const policy = await read(`.${sitePageAddress("privacy", language)}.html`);
    for (const link of requiredInPolicy) expect(policy).toContain(`href="${link}"`);
    expect(policy).toMatch(/YouTube API (Services|서비스)/);
    expect(policy).toMatch(/Limited Use/);
    expect(policy).toMatch(/30( days|일)/);
  });

  test.each(["en", "ko"])("the %s home page leads to the policy and the app", async (language) => {
    const home = await read(`.${sitePageAddress("about", language)}.html`);
    expect(home).toContain(`href="${sitePageAddress("privacy", language)}"`);
    expect(home).toContain('href="/"');
    expect(home).toContain('href="https://www.youtube.com/t/terms"');
  });

  test.each(["about", "privacy"] as const)("both languages of %s say the same", async (page) => {
    const [english, korean] = await Promise.all([read(`${page}.html`), read(`ko/${page}.html`)]);
    expect(outline(korean)).toEqual(outline(english));
    expect(korean).toContain('<html lang="ko">');
    expect(english).toContain('<html lang="en">');
  });

  test("every picture exists and is described", async () => {
    for (const path of ["about.html", "ko/about.html"]) {
      const pictures = (await read(path)).match(/<(img|source)\b[^>]*>/g) ?? [];
      expect(pictures.length).toBeGreaterThan(0);
      for (const picture of pictures) {
        const source = picture.match(/src(?:set)?="\/([^"]+)"/)?.[1] ?? "";
        expect(await Bun.file(new URL(source, root)).exists()).toBe(true);
        expect(picture).toMatch(/width="\d+"\s+height="\d+"/);
        if (picture.startsWith("<img")) expect(picture).toMatch(/alt="[^"]{20,}"/);
      }
    }
  });

  test("the pages need no JavaScript", async () => {
    for (const path of ["about.html", "privacy.html", "ko/about.html", "ko/privacy.html"])
      expect(await read(path)).not.toContain("<script");
  });
});

/** The order of sections, list entries and links, without their words and with one address for both languages. */
function outline(html: string) {
  const body = html.slice(html.indexOf("<main"));
  return [...body.matchAll(/<(h[1-3]|li|tr|section|figure|a)\b([^>]*)>/g)].map(([, tag, rest]) => {
    const address = rest.match(/href="([^"]+)"/)?.[1];
    return address ? `${tag} ${address.replace(/(^|\/)ko\//, "$1")}` : tag;
  });
}
