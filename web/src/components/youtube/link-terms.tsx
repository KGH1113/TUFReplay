import type { ReactNode } from "react";
import { Trans, useTranslation } from "react-i18next";
import { cn } from "@/shared/lib/cn";

const links = {
  terms: "https://www.youtube.com/t/terms",
  privacy: "https://www.google.com/policies/privacy",
  account: "https://security.google.com/settings/security/permissions",
};

/** What linking is for and what it agrees to. YouTube asks for these links wherever one can link. */
export function LinkTerms({ className }: { className?: string }) {
  const { t } = useTranslation("youtube");
  return (
    <div
      className={cn(
        "space-y-1 text-[11px] leading-relaxed text-pretty text-muted-foreground",
        className,
      )}
    >
      <p>
        {t("legal.use")}{" "}
        <Trans t={t} i18nKey="legal.remove" components={{ account: <TermsLink to="account" /> }} />
      </p>
      <p>
        <Trans
          t={t}
          i18nKey="legal.agree"
          components={{ terms: <TermsLink to="terms" />, privacy: <TermsLink to="privacy" /> }}
        />
      </p>
    </div>
  );
}

/** Where Google lists and removes the access that linking gave. */
export function GoogleAccessNote({ className }: { className?: string }) {
  const { t } = useTranslation("youtube");
  return (
    <p className={cn("text-[11px] leading-relaxed text-muted-foreground", className)}>
      <Trans t={t} i18nKey="settings.access" components={{ account: <TermsLink to="account" /> }} />
    </p>
  );
}

function TermsLink({ to, children }: { to: keyof typeof links; children?: ReactNode }) {
  return (
    <a
      href={links[to]}
      target="_blank"
      rel="noopener noreferrer"
      className="rounded-sm whitespace-nowrap text-foreground/85 underline decoration-muted-foreground/50 underline-offset-2 outline-none hover:text-foreground hover:decoration-foreground focus-visible:ring-2 focus-visible:ring-ring"
    >
      {children}
    </a>
  );
}
