import { useCallback, useState } from "react";
import { useTranslation } from "react-i18next";
import { toast } from "sonner";
import { useTransientFlag } from "@/hooks/shared/use-transient-flag";

/** Copies a video's link. `copied` is true for a moment afterwards, for a button that says so. */
export function useCopyLink() {
  const { t } = useTranslation("youtube");
  const [copies, setCopies] = useState(0);
  const copied = useTransientFlag(copies ? String(copies) : "", 1_600);
  const copy = useCallback(
    async (url: string) => {
      try {
        await navigator.clipboard.writeText(url);
        setCopies((count) => count + 1);
        return true;
      } catch {
        toast.error(t("toast.copyFailed"), { description: url });
        return false;
      }
    },
    [t],
  );
  return { copied, copy };
}
