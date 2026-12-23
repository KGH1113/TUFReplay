import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useCallback, useEffect } from "react";
import { useApiPromise } from "@/api/app-api-provider";
import type { YouTubeApi } from "@/api/youtube/youtube-api";
import type { VideoDetails, YouTubeLink, YouTubeUpload } from "@/models/youtube/youtube-model";
import { ApiError } from "@/shared/errors/api-error";

export const youTubeQueryKeys = {
  link: ["youtube", "link"] as const,
  upload: ["youtube", "upload"] as const,
};

export type YouTubeControl = ReturnType<typeof useYouTube>;

/**
 * The linked channel and the one upload that can run, kept current by the game's events. The game
 * owns both: closing the page neither stops an upload nor loses it.
 */
export function useYouTube(enabled: boolean) {
  const promise = useApiPromise();
  const queryClient = useQueryClient();

  const api = useCallback(async (): Promise<YouTubeApi> => {
    const youTube = (await promise).youTube;
    if (!youTube)
      throw new ApiError("Update TUFReplay and restart ADOFAI to upload videos.", {
        kind: "domain",
        code: "youtube_unavailable",
      });
    return youTube;
  }, [promise]);

  const linkQuery = useQuery({
    queryKey: youTubeQueryKeys.link,
    queryFn: async () => (await api()).readLink(),
    enabled,
  });
  const uploadQuery = useQuery({
    queryKey: youTubeQueryKeys.upload,
    queryFn: async () => (await api()).readUpload(),
    enabled,
  });

  const showLink = useCallback(
    (link: YouTubeLink) => {
      queryClient.setQueryData(youTubeQueryKeys.link, link);
      // Unlinking forgets the last upload too, which has no event of its own.
      if (link.status === "unlinked") queryClient.setQueryData(youTubeQueryKeys.upload, null);
    },
    [queryClient],
  );
  const showUpload = useCallback(
    (upload: YouTubeUpload) => queryClient.setQueryData(youTubeQueryKeys.upload, upload),
    [queryClient],
  );

  useEffect(() => {
    let disposed = false;
    const stops: (() => void)[] = [];
    void promise
      .then((app) => {
        if (disposed) return;
        stops.push(
          app.events.on("youtube-link.changed", showLink),
          app.events.on("youtube-upload.changed", showUpload),
        );
      })
      .catch(() => {});
    return () => {
      disposed = true;
      for (const stop of stops) stop();
    };
  }, [promise, showLink, showUpload]);

  const linkAction = useMutation({
    mutationFn: async (action: "startLink" | "cancelLink" | "unlink") => (await api())[action](),
    onSuccess: showLink,
  });
  const startUpload = useMutation({
    mutationFn: async ({
      runId,
      levelName,
      details,
      thumbnail,
    }: {
      runId: string;
      levelName: string;
      details: VideoDetails;
      thumbnail: Blob | null;
    }) => (await api()).startUpload(runId, levelName, details, thumbnail),
    onSuccess: showUpload,
  });
  const uploadAction = useMutation({
    mutationFn: async ({
      action,
      uploadId,
    }: {
      action: "resumeUpload" | "cancelUpload" | "retryThumbnail";
      uploadId: string;
    }) => (await api())[action](uploadId),
    onSuccess: showUpload,
  });

  return {
    link: linkQuery.data ?? null,
    upload: uploadQuery.data ?? null,
    loading: linkQuery.isPending,
    error: linkQuery.error ?? null,
    refresh: () => {
      void linkQuery.refetch();
      void uploadQuery.refetch();
    },
    linkAction,
    startUpload,
    uploadAction,
    readRenderedVideo: useCallback(
      async (runId: string) => (await api()).readRenderedVideo(runId),
      [api],
    ),
    openRenderedVideo: useCallback(
      async (runId: string) => (await api()).openRenderedVideo(runId),
      [api],
    ),
    readThumbnail: useCallback(
      async (uploadId: string) => (await api()).readThumbnail(uploadId),
      [api],
    ),
    revealRenderedVideo: useCallback(
      async (runId: string) => (await api()).revealRenderedVideo(runId),
      [api],
    ),
  };
}
