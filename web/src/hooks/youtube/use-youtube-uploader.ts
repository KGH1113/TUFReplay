import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { toast } from "sonner";
import { useObjectUrl } from "@/hooks/shared/use-object-url";
import { useStableCallback } from "@/hooks/shared/use-stable-callback";
import { useCopyLink } from "@/hooks/youtube/use-copy-link";
import { useThumbnails } from "@/hooks/youtube/use-thumbnails";
import type { YouTubeControl } from "@/hooks/youtube/use-youtube";
import {
  readVideoDraft,
  readVideoPreferences,
  removeVideoDraft,
  saveVideoDraft,
  saveVideoPreferences,
} from "@/hooks/youtube/video-details-storage";
import type { ActivityRun, LevelMetadata } from "@/models/activity/activity-model";
import { describeLevel } from "@/models/activity/level-description";
import { nextVideoPreferences, prefillVideoDetails } from "@/models/youtube/prefilled-details";
import type { Thumbnail } from "@/models/youtube/thumbnail";
import {
  describeUpload,
  detailsLocked,
  linkProblem,
  type UploadView,
  type VideoState,
} from "@/models/youtube/upload-view";
import {
  uploadRunning,
  type VideoDetails,
  type YouTubeUpload,
} from "@/models/youtube/youtube-model";
import { ApiError } from "@/shared/errors/api-error";
import { type FoldOffset, uploadHomeOffset } from "./upload-home";

/** The run in the window. After a reload only the upload itself is known, without its run. */
interface Subject {
  runId: string;
  levelName: string;
  run: ActivityRun | null;
  metadata: LevelMetadata | null;
}

const emptyDetails: VideoDetails = {
  title: "",
  description: "",
  tags: [],
  categoryId: "20",
  privacy: "unlisted",
  madeForKids: false,
};

/** The message about how the last upload ended. */
export const uploadNewsId = "youtube-upload";

export type YouTubeUploader = ReturnType<typeof useYouTubeUploader>;

/**
 * The upload window: from a run to its video on YouTube, starting with whatever is missing. The
 * game does the uploading, so closing the window only changes where the progress shows.
 */
export function useYouTubeUploader({
  youTube,
  online,
  runs,
  metadata,
  timeZone,
  makeVideo,
}: {
  youTube: YouTubeControl;
  online: boolean;
  /** The runs on the page and the level they belong to, which keep the open window current. */
  runs: ActivityRun[];
  metadata: LevelMetadata | null;
  timeZone: string;
  /** Opens Make a video and calls back when it was finished or closed. */
  makeVideo: (run: ActivityRun, done: (made: boolean) => void) => void;
}) {
  const { t, i18n } = useTranslation("youtube");
  const { t: activityT } = useTranslation("activity");
  const locale = i18n.resolvedLanguage ?? "en";
  const queryClient = useQueryClient();
  const { copied, copy } = useCopyLink();
  const { link, upload, startUpload, uploadAction, linkAction } = youTube;

  const [open, setOpen] = useState(false);
  // Kept after closing so the window keeps its content while it goes away.
  const [subject, setSubject] = useState<Subject | null>(null);
  const [shownUploadId, setShownUploadId] = useState<string | null>(null);
  const [typed, setTyped] = useState<VideoDetails | null>(null);
  /** Problems with a sent field stay until something changed. */
  const [changedSince, setChangedSince] = useState(false);
  const [expectVideo, setExpectVideo] = useState(false);
  const [fold, setFold] = useState<FoldOffset | null>(null);
  const returnFocus = useRef<HTMLElement | null>(null);
  const subjects = useRef(new Map<string, Subject>());

  const listed = subject ? runs.find((run) => run.id === subject.runId) : undefined;
  const run = listed ?? subject?.run ?? null;
  const level = listed && metadata ? metadata : (subject?.metadata ?? null);
  const levelName = level ? describeLevel(level, activityT).name : (subject?.levelName ?? "");

  const videoKey = ["youtube", "video", subject?.runId ?? null];
  const videoQuery = useQuery({
    queryKey: videoKey,
    queryFn: async () => youTube.readRenderedVideo(subject?.runId ?? ""),
    enabled: open && online && subject !== null,
  });
  const video = videoQuery.data ?? null;
  const hadVideo =
    expectVideo ||
    run?.hasRenderedVideo === true ||
    (upload !== null && upload.runId === subject?.runId);
  const videoState: VideoState =
    video || (videoQuery.data === undefined && hadVideo) ? "ready" : hadVideo ? "missing" : "none";

  const prefilled = useMemo(
    () =>
      open && run && level
        ? prefillVideoDetails({
            run,
            metadata: level,
            preferences: readVideoPreferences(),
            t,
            activityT,
            locale,
            timeZone,
          })
        : null,
    [open, run, level, t, activityT, locale, timeZone],
  );

  const actionError = startUpload.error ?? uploadAction.error;
  const view: UploadView = describeUpload({
    runId: subject?.runId ?? "",
    shownUploadId,
    upload,
    linked: link?.status === "linked",
    hasVideo: videoState === "ready",
    online,
    starting: startUpload.isPending,
    startError: actionError ? errorCode(actionError) : null,
  });
  const sent =
    upload && upload.uploadId === shownUploadId && upload.runId === subject?.runId ? upload : null;
  const locked = detailsLocked(view);

  const thumbnails = useThumbnails();
  const chosen = subject ? thumbnails.chosenFor(subject.runId) : undefined;
  const went = sent ? thumbnails.sentWith(sent.uploadId) : undefined;
  // After a reload only the game still has the picture that went out.
  const savedThumbnail = useQuery({
    queryKey: ["youtube", "thumbnail", sent?.uploadId ?? null],
    queryFn: async () => youTube.readThumbnail(sent?.uploadId ?? ""),
    enabled: open && online && Boolean(sent?.thumbnail) && went === undefined,
    staleTime: Number.POSITIVE_INFINITY,
  }).data;
  const saved = sent?.thumbnail && went === undefined ? (savedThumbnail ?? null) : null;
  const savedUrl = useObjectUrl(chosen === undefined || locked ? saved : null);
  const thumbnail = (locked || chosen === undefined ? went : chosen) ?? null;

  // A failure stands out in the sidebar until its window was opened.
  const [seenFailure, setSeenFailure] = useState<string | null>(null);
  const failed =
    upload?.state === "failed" ||
    (upload?.state === "completed" && upload.thumbnail?.state === "failed")
      ? upload
      : null;
  const watchingFailure = open && failed?.uploadId === shownUploadId ? shownUploadId : null;
  useEffect(() => {
    if (watchingFailure) setSeenFailure(watchingFailure);
  }, [watchingFailure]);
  const videoGone =
    sent?.errorCode === "youtube_video_missing" || sent?.errorCode === "youtube_video_changed";
  const { refetch: refetchVideo } = videoQuery;
  useEffect(() => {
    if (open && videoGone) void refetchVideo();
  }, [open, videoGone, refetchVideo]);
  const details =
    (locked && sent ? sent.details : (typed ?? sent?.details ?? prefilled)) ?? emptyDetails;

  const show = (next: Subject, uploadId: string | null, from: FoldOffset | null) => {
    subjects.current.set(next.runId, next);
    startUpload.reset();
    uploadAction.reset();
    linkAction.reset();
    queryClient.removeQueries({ queryKey: ["youtube", "video", next.runId] });
    setSubject(next);
    setShownUploadId(uploadId);
    setTyped(readVideoDraft(next.runId));
    setChangedSince(false);
    setExpectVideo(false);
    setFold(from);
    setOpen(true);
  };

  /** From a run: its running or stopped upload when there is one, and otherwise a new one. */
  const openRun = useStableCallback((next: ActivityRun, justMade?: boolean) => {
    returnFocus.current = null;
    const current =
      upload?.runId === next.id && upload.state !== "completed" && upload.state !== "cancelled";
    show(
      {
        runId: next.id,
        levelName: metadata ? describeLevel(metadata, activityT).name : "",
        run: next,
        metadata,
      },
      current && !justMade ? upload.uploadId : null,
      null,
    );
    setExpectVideo(justMade === true);
  });

  /** Back to the last upload, from where its progress shows. */
  const openUpload = useStableCallback((opener?: HTMLElement | null) => {
    if (!upload) return;
    returnFocus.current = opener ?? null;
    const known = subjects.current.get(upload.runId);
    const listedRun = runs.find((candidate) => candidate.id === upload.runId) ?? null;
    show(
      known ?? {
        runId: upload.runId,
        levelName: upload.levelName,
        run: listedRun,
        metadata: listedRun ? metadata : null,
      },
      upload.uploadId,
      uploadHomeOffset(),
    );
  });

  const close = useStableCallback(() => {
    // A running upload goes on in the sidebar, so the window folds into it.
    setFold(view.kind === "progress" ? uploadHomeOffset() : null);
    setOpen(false);
  });

  const restoreFocus = useStableCallback(() => {
    const target = returnFocus.current;
    if (target?.isConnected) target.focus();
    else if (subject)
      document
        .querySelector<HTMLElement>(`[data-run-select="${CSS.escape(subject.runId)}"]`)
        ?.focus({ preventScroll: true });
  });

  const setDetails = useStableCallback((change: Partial<VideoDetails>) => {
    if (!subject || locked) return;
    const next = { ...details, ...change };
    setTyped(next);
    setChangedSince(true);
    saveVideoDraft(subject.runId, next);
  });

  const setThumbnail = useStableCallback((next: Thumbnail | null) => {
    if (!subject || locked) return;
    thumbnails.choose(subject.runId, next);
    setChangedSince(true);
  });

  const send = useStableCallback(() => {
    if (!subject) return;
    const sameThumbnail =
      chosen === undefined || chosen === (went ?? (sent?.thumbnail ? undefined : null));
    // The game can go on with what already arrived, unless something has changed since.
    if (sent?.canResume && sameDetails(sent.details, details) && sameThumbnail) {
      startUpload.reset();
      uploadAction.mutate({ action: "resumeUpload", uploadId: sent.uploadId });
      return;
    }
    saveVideoPreferences(nextVideoPreferences(details, level, readVideoPreferences()));
    setChangedSince(false);
    startUpload.mutate(
      {
        runId: subject.runId,
        levelName,
        details,
        thumbnail: thumbnail?.image ?? (chosen === undefined ? saved : null),
      },
      {
        onSuccess: (started) => {
          setShownUploadId(started.uploadId);
          if (thumbnail || chosen === null) thumbnails.send(started.uploadId, thumbnail);
        },
      },
    );
  });

  const cancel = useStableCallback(() => {
    if (sent) uploadAction.mutate({ action: "cancelUpload", uploadId: sent.uploadId });
  });

  const retryThumbnail = useStableCallback(() => {
    if (sent) uploadAction.mutate({ action: "retryThumbnail", uploadId: sent.uploadId });
  });

  const makeRunVideo = useStableCallback(() => {
    if (!run) return;
    const current = { runId: run.id, levelName, run, metadata: level };
    setFold(null);
    setOpen(false);
    makeVideo(run, (made) => {
      show(current, made ? null : shownUploadId, null);
      setExpectVideo(made);
    });
  });

  const revealVideo = useStableCallback(() => {
    if (!subject) return;
    youTube
      .revealRenderedVideo(subject.runId)
      .catch(() => false)
      .then((shown: boolean) => {
        if (!shown) toast.error(t("toast.revealFailed"));
      });
  });

  /** Copies from outside the window, where nothing else says that it worked. */
  const copyLink = useStableCallback((url: string) => {
    void copy(url).then((done) => done && toast.success(t("toast.linkCopied")));
  });

  useUploadNews({
    upload,
    watching: open && upload?.uploadId === shownUploadId,
    onCompleted: (runId) => thumbnails.choose(runId, undefined),
    onCopy: copyLink,
    onOpen: () => openUpload(),
  });
  useSwitchNews(youTube);

  return {
    open,
    fold,
    runId: subject?.runId ?? null,
    run,
    levelName,
    view,
    details,
    locked,
    changedSince,
    sent,
    newFailure: failed && failed.uploadId !== seenFailure ? failed : null,
    pending: startUpload.isPending || uploadAction.isPending,
    video,
    videoState,
    /** The run already has a video on YouTube, so another upload adds a second one. */
    uploadedBefore: view.kind === "ready" && Boolean(run?.youTubeVideo),
    metadata: level,
    thumbnail,
    thumbnailUrl: thumbnail?.url ?? savedUrl,
    copied,
    copy,
    copyLink,
    openRun,
    openUpload,
    close,
    restoreFocus,
    setDetails,
    setThumbnail,
    retryThumbnail,
    send,
    cancel,
    makeVideo: run ? makeRunVideo : null,
    revealVideo,
  };
}

/** Says once how an upload ended while its window was closed, and forgets the draft it came from. */
function useUploadNews({
  upload,
  watching,
  onCompleted,
  onCopy,
  onOpen,
}: {
  upload: YouTubeUpload | null;
  watching: boolean;
  onCompleted: (runId: string) => void;
  onCopy: (url: string) => void;
  onOpen: () => void;
}) {
  const { t } = useTranslation("youtube");
  const running = useRef<string | null>(null);
  const copy = useStableCallback(onCopy);
  const open = useStableCallback(onOpen);
  const tell = useStableCallback((ended: YouTubeUpload) => {
    // Only news: an upload that ended before this page saw it is on its run already.
    const seen = running.current === ended.uploadId;
    running.current = uploadRunning(ended) ? ended.uploadId : null;
    if (!seen || uploadRunning(ended)) return;
    if (ended.state === "completed") {
      removeVideoDraft(ended.runId);
      onCompleted(ended.runId);
    }
    if (watching || ended.state === "cancelled") return;
    const level = ended.levelName;
    if (ended.state === "completed" && ended.thumbnail?.state === "failed") {
      toast.warning(t("toast.noThumbnail", { level }), {
        id: uploadNewsId,
        duration: 12_000,
        action: { label: t("toast.seeWhy"), onClick: () => open() },
      });
      return;
    }
    if (ended.state === "completed" && ended.video) {
      const { url, privacy, channelTitle } = ended.video;
      toast.success(t("toast.done", { level }), {
        id: uploadNewsId,
        description: [t(`details.${privacy}`), channelTitle].filter(Boolean).join(" · "),
        duration: 12_000,
        action: { label: t("status.copyLink"), onClick: () => copy(url) },
      });
      return;
    }
    toast.error(t(ended.state === "interrupted" ? "toast.stopped" : "toast.failed", { level }), {
      id: uploadNewsId,
      duration: 12_000,
      action: { label: t("toast.seeWhy"), onClick: () => open() },
    });
  });
  const key = upload ? `${upload.uploadId}:${upload.state}` : null;
  // biome-ignore lint/correctness/useExhaustiveDependencies: Progress alone is not news.
  useEffect(() => {
    if (upload) tell(upload);
  }, [key]);
}

/** Another channel can fail to link while the first one stays, which no step is left to say. */
function useSwitchNews({ link }: YouTubeControl) {
  const { t } = useTranslation("youtube");
  const switching = useRef(false);
  const status = link?.status;
  const code = link?.errorCode ?? null;
  const hasChannel = Boolean(link?.channel);
  useEffect(() => {
    if (switching.current && status === "linked" && code) {
      const problem = linkProblem(code);
      if (problem !== "cancelled") toast.warning(t(`linkProblems.${problem}`));
    }
    switching.current = status === "linking" && hasChannel;
  }, [status, code, hasChannel, t]);
}

function errorCode(cause: unknown) {
  if (!(cause instanceof ApiError)) return "youtube_upload_failed";
  return cause.kind === "connection" ? "ipc_unavailable" : (cause.code ?? "youtube_upload_failed");
}

function sameDetails(left: VideoDetails, right: VideoDetails) {
  return (
    JSON.stringify(Object.entries(left).sort()) === JSON.stringify(Object.entries(right).sort())
  );
}
