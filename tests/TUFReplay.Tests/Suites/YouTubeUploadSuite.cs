using System.Net.Http;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using TUFReplay.Replay.Export;
using TUFReplay.Shared.Database;
using TUFReplay.YouTube;
using TUFReplay.YouTube.Auth;
using TUFReplay.YouTube.Models;
using TUFReplay.YouTube.Repositories;
using TUFReplay.YouTube.Uploads;
using static TestFixture;

// Bringing a run's video to YouTube, with everything that can happen on the way.
internal static class YouTubeUploadSuite
{
  private const int Block = FakeYouTube.Block;

  internal static void RunAll(string root)
  {
    TestVideoArrivesAsItIs(root);
    TestLostConnectionContinues(root);
    TestYouTubeTroubleIsWaitedOut(root);
    TestGameplayStopsTheUpload(root);
    TestClosingTheGameKeepsWhatArrived(root);
    TestInterruptedUploadWaitsThirtyDays(root);
    TestCancelledUploadNeverComesBack(root);
    TestCancelAfterTheLastByte(root);
    TestPermanentRefusals(root);
    TestDailyLimitIsNotWaitedOut(root);
    TestLinkCanExpireOnTheWay(root);
    TestUnidentifiedChannelCannotUpload(root);
    TestChangedOrMissingVideo(root);
    TestAnotherChannelStartsOver(root);
    TestOneUploadAtATime(root);
    TestDeletedRun(root);
    TestUnlinkForgetsVideos(root);
    TestThumbnailFollowsTheVideo(root);
    TestVideoArrivesWithoutItsThumbnail(root);
    TestThumbnailSurvivesARestart(root);
    TestThumbnailRules();
    TestDetailsRules();
    TestTransferRate();
    TestExistingDatabaseGainsVideoTables(root);
  }

  private static void TestVideoArrivesAsItIs(string root)
  {
    using var setup = new Setup(root, "upload", 4 * Block + 1234);
    setup.Server.AppliedPrivacy = "private";
    Assert(RunRepository.Get("run").HasRenderedVideo, "The run did not know about its video.");

    YouTubeUploadSnapshot started = setup.Uploads.Start("run", "Cry", setup.Details);
    Assert(started.State == YouTubeUploadStates.Preparing && started.TotalBytes == setup.Video.Length, "Wrong start.");
    YouTubeUploadSnapshot done = setup.Finish();

    Assert(done.State == YouTubeUploadStates.Completed, "The upload ended as " + done.State + ", " + done.ErrorCode);
    Assert(setup.Server.Received.SequenceEqual(setup.Video), "YouTube got another file.");
    Assert(
      setup.Server.Log.SequenceEqual(
        new[] { "exchange", "start", "send 0-524287", "send 524288-1048575", "send 1048576-1049809" }
      ),
      "Unexpected requests: " + string.Join(", ", setup.Server.Log)
    );
    JObject sent = setup.Server.Metadata;
    Assert(
      (string)sent["snippet"]["title"] == setup.Details.Title
        && (string)sent["snippet"]["description"] == setup.Details.Description
        && sent["snippet"]["tags"].Values<string>().SequenceEqual(setup.Details.Tags)
        && (string)sent["snippet"]["categoryId"] == "20"
        && (string)sent["status"]["privacyStatus"] == "unlisted"
        && (bool)sent["status"]["selfDeclaredMadeForKids"] == false,
      "The details did not arrive as they were written: " + sent
    );
    Assert(YouTubeRepository.LoadVideo("run").ChannelId == "UC-test", "The video's channel was not remembered.");
    Assert(
      done.Video.Url == "https://youtu.be/video-1" && done.Video.Privacy == "private",
      "The result did not say what YouTube applied."
    );
    Assert(setup.States.Last() == YouTubeUploadStates.Completed && done.UploadedBytes == done.TotalBytes, "Not done.");
    Assert(setup.ProgressNeverWentBack, "The shown progress went back.");

    RunRecord run = RunRepository.Get("run");
    Assert(
      run.YouTubeVideo?.VideoId == "video-1" && run.YouTubeVideo.Privacy == "private",
      "The run forgot its video."
    );
    Assert(YouTubeRepository.LoadUnfinished() == null, "A finished upload was kept as unfinished.");
    Console.WriteLine("PASS a run's video and its details arrive on YouTube exactly as they are");
  }

  private static void TestLostConnectionContinues(string root)
  {
    using var setup = new Setup(root, "upload-lost", 6 * Block);
    // Half of the first range arrives, then nothing at all, then the answer to a finished range is lost.
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(setup.Server.DropAfter(Block + 5000));
    setup.Server.NextUploadAnswers.Enqueue(_ => throw new HttpRequestException("No route to host."));
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(setup.Server.DropAfter(2 * Block));
    setup.Uploads.Start("run", "Cry", setup.Details);
    YouTubeUploadSnapshot done = setup.Finish();

    Assert(done.State == YouTubeUploadStates.Completed, "The upload ended as " + done.State + ", " + done.ErrorCode);
    Assert(setup.Server.Received.SequenceEqual(setup.Video), "The pieces were put together wrongly.");
    Assert(setup.Server.Sessions == 1, "A lost connection started the upload over.");
    Assert(setup.States.Contains(YouTubeUploadStates.Waiting), "Waiting for the connection was not shown.");
    Assert(setup.ProgressNeverWentBack, "The shown progress went back.");
    Assert(setup.Delays[0].TotalSeconds is >= 1 and < 2, "The first retry did not come soon.");
    Console.WriteLine("PASS a lost connection continues from the last block that arrived");
  }

  private static void TestYouTubeTroubleIsWaitedOut(string root)
  {
    using (var setup = new Setup(root, "upload-503", 3 * Block))
    {
      setup.Server.NextUploadAnswers.Enqueue(FakeYouTube.Refuse(503, "backendError"));
      setup.Server.NextUploadAnswers.Enqueue(
        FakeYouTube.Refuse(429, "rateLimitExceeded", "Quota exceeded for limit 'per minute'.", "1/min/{project}")
      );
      setup.Server.NextUploadAnswers.Enqueue(null);
      setup.Server.NextUploadAnswers.Enqueue(FakeYouTube.Refuse(500, "internalError"));
      setup.Uploads.Start("run", "Cry", setup.Details);
      Assert(setup.Finish().State == YouTubeUploadStates.Completed, "YouTube's trouble ended the upload.");
      Assert(setup.Server.Received.SequenceEqual(setup.Video), "The video did not arrive whole.");
      Assert(setup.Delays.Count == 3, "YouTube was not given time: " + setup.Delays.Count);
    }
    using (var setup = new Setup(root, "upload-session-gone", 5 * Block))
    {
      setup.Server.NextUploadAnswers.Enqueue(null);
      setup.Server.NextUploadAnswers.Enqueue(null);
      setup.Server.NextUploadAnswers.Enqueue(FakeYouTube.SessionGone);
      setup.Uploads.Start("run", "Cry", setup.Details);
      Assert(setup.Finish().State == YouTubeUploadStates.Completed, "An expired session ended the upload.");
      Assert(
        setup.Server.Sessions == 2 && setup.Server.Received.SequenceEqual(setup.Video),
        "The upload did not start over after its session expired."
      );
    }
    using (var setup = new Setup(root, "upload-token-ended", 4 * Block))
    {
      setup.Server.NextUploadAnswers.Enqueue(null);
      setup.Server.NextUploadAnswers.Enqueue(null);
      setup.Server.NextUploadAnswers.Enqueue(FakeYouTube.Refuse(401, "authError"));
      setup.Uploads.Start("run", "Cry", setup.Details);
      Assert(setup.Finish().State == YouTubeUploadStates.Completed, "An ended access token ended the upload.");
      Assert(setup.Server.Refreshes == 1 && setup.Server.Sessions == 1, "The access token was not simply renewed.");
      Assert(setup.Server.Received.SequenceEqual(setup.Video), "The video did not arrive whole.");
    }
    using (var setup = new Setup(root, "upload-gave-up", 2 * Block))
    {
      setup.Uploads.Changed += upload => setup.Server.Offline |= upload.State == YouTubeUploadStates.Uploading;
      setup.Uploads.Start("run", "Cry", setup.Details);
      YouTubeUploadSnapshot stopped = setup.Finish();
      Assert(
        stopped.State == YouTubeUploadStates.Interrupted
          && stopped.ErrorCode == YouTubeErrors.ConnectionLost
          && stopped.CanResume,
        "A connection that never returned ended as " + stopped.State + ", " + stopped.ErrorCode
      );
      double waited = setup.Delays.Sum(delay => delay.TotalMinutes);
      Assert(waited is > 45 and < 90, "It waited " + waited + " minutes for the connection.");
    }
    Console.WriteLine("PASS YouTube's own trouble is waited out");
  }

  private static void TestGameplayStopsTheUpload(string root)
  {
    // Progress is normally told four times a second, which is too rare for a file this small.
    using var setup = new Setup(root, "upload-gameplay", 6 * Block, progressEvery: TimeSpan.Zero);
    int sentWhilePlaying = 0;
    setup.Uploads.Changed += upload =>
    {
      if (upload.State == YouTubeUploadStates.Uploading && upload.UploadedBytes > Block && !setup.Pause.Used)
        setup.Pause.Begin(() => sentWhilePlaying = setup.Server.Received.Length);
    };
    setup.Uploads.Start("run", "Cry", setup.Details);
    YouTubeUploadSnapshot done = setup.Finish();

    Assert(setup.Pause.Used && setup.States.Contains(YouTubeUploadStates.Paused), "The upload went on during play.");
    Assert(sentWhilePlaying < setup.Video.Length, "The upload finished before it paused.");
    Assert(done.State == YouTubeUploadStates.Completed, "The upload did not continue after the run.");
    Assert(setup.Server.Received.SequenceEqual(setup.Video), "The video did not arrive whole.");
    Assert(setup.Delays.Count == 0, "Playing was treated like a lost connection.");
    Console.WriteLine("PASS an upload stops within one piece when a run starts, and continues after it");
  }

  private static void TestClosingTheGameKeepsWhatArrived(string root)
  {
    using var setup = new Setup(root, "upload-restart", 6 * Block);
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(setup.Server.DropAfter(Block, before: () => setup.Uploads.Dispose()));
    YouTubeUploadSnapshot started = setup.Uploads.Start("run", "Cry", setup.Details);
    setup.Uploads.Work.Wait();
    Assert(setup.Uploads.Snapshot().State == YouTubeUploadStates.Interrupted, "Closing the game was not noticed.");

    // The game starts again.
    YouTubeUploads restarted = setup.CreateUploads();
    restarted.Restore();
    YouTubeUploadSnapshot waiting = restarted.Snapshot();
    Assert(
      waiting.Id == started.Id && waiting.State == YouTubeUploadStates.Interrupted && waiting.CanResume,
      "The upload was forgotten."
    );
    Assert(
      waiting.UploadedBytes >= 2 * Block && waiting.Details.Title == setup.Details.Title && waiting.LevelName == "Cry",
      "The upload lost its progress or its text."
    );
    int before = setup.Server.Log.Count;
    restarted.Resume(waiting.Id);
    restarted.Work.Wait();
    Assert(restarted.Snapshot().State == YouTubeUploadStates.Completed, "The upload could not be continued.");
    Assert(setup.Server.Sessions == 1 && setup.Server.Received.SequenceEqual(setup.Video), "It started over.");
    Assert(
      setup.Server.Log.Skip(before).First(entry => entry != "refresh") == "ask",
      "YouTube was not asked first how much it has."
    );
    Assert(YouTubeRepository.LoadUnfinished() == null, "The finished upload would come back after a restart.");
    Console.WriteLine("PASS an upload the game closed on continues after the next start");
  }

  private static void TestInterruptedUploadWaitsThirtyDays(string root)
  {
    using var setup = new Setup(root, "upload-waits", 4 * Block);
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(setup.Server.DropAfter(Block, before: () => setup.Uploads.Dispose()));
    setup.Uploads.Start("run", "Cry", setup.Details, setup.Thumbnail);
    setup.Uploads.Work.Wait();

    void Age(int days)
    {
      using SqliteConnection connection = Database.OpenConnection();
      using SqliteCommand command = connection.CreateCommand();
      command.CommandText = "UPDATE youtube_unfinished_uploads SET started_at_utc=@time";
      command.Parameters.AddWithValue("@time", YouTubeRepository.Text(DateTime.UtcNow.AddDays(-days)));
      Assert(command.ExecuteNonQuery() == 1, "The interrupted upload was not kept.");
    }

    Age(29);
    YouTubeUploads restarted = setup.CreateUploads();
    restarted.Restore();
    Assert(restarted.Snapshot()?.CanResume == true, "An upload was forgotten before its time.");
    Assert(YouTubeRepository.LoadUnfinished().StartedAtUtc < DateTime.UtcNow.AddDays(-28), "It looked new again.");

    Age(31);
    restarted = setup.CreateUploads();
    restarted.Restore();
    Assert(
      restarted.Snapshot() == null && YouTubeRepository.LoadUnfinished() == null && CountThumbnails() == 0,
      "YouTube's part of an upload was kept for more than thirty days."
    );
    Console.WriteLine("PASS an interrupted upload can be continued for thirty days");
  }

  private static void TestCancelledUploadNeverComesBack(string root)
  {
    using var setup = new Setup(root, "upload-cancel", 6 * Block);
    string id = null;
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(setup.Server.DropAfter(Block, before: () => setup.Uploads.Cancel(id)));
    setup.Server.Offline = true;
    id = setup.Uploads.Start("run", "Cry", setup.Details).Id;
    setup.Server.Offline = false;
    YouTubeUploadSnapshot cancelled = setup.Finish();
    Assert(
      cancelled.State == YouTubeUploadStates.Cancelled && !cancelled.CanResume && cancelled.ErrorCode == null,
      "Cancelling ended as " + cancelled.State + ", " + cancelled.ErrorCode
    );
    Assert(YouTubeRepository.LoadUnfinished() == null, "The cancelled upload would come back after a restart.");
    Assert(
      YouTubeLinkSuite.CodeOf(() => setup.Uploads.Resume(id)) == YouTubeErrors.UploadNotFound,
      "A cancelled upload could be continued."
    );
    Assert(RunRepository.Get("run").YouTubeVideo == null, "A cancelled upload counts as uploaded.");
    Console.WriteLine("PASS a cancelled upload stays cancelled");
  }

  private static void TestCancelAfterTheLastByte(string root)
  {
    using var setup = new Setup(root, "upload-cancel-late", 2 * Block);
    string id = null;
    setup.Server.NextUploadAnswers.Enqueue(null);
    // Everything arrives, and the person cancels before YouTube's answer does.
    setup.Server.NextUploadAnswers.Enqueue(setup.Server.DropAfter(int.MaxValue, after: () => setup.Uploads.Cancel(id)));
    setup.Uploads.Changed += upload => id = upload.Id;
    setup.Uploads.Start("run", "Cry", setup.Details);
    YouTubeUploadSnapshot done = setup.Finish();
    Assert(setup.States.Contains(YouTubeUploadStates.Cancelled), "The upload was not cancelled.");
    Assert(
      done.State == YouTubeUploadStates.Completed && done.Video?.VideoId == "video-1",
      "A video that reached YouTube was reported as " + done.State
    );
    Assert(RunRepository.Get("run").YouTubeVideo != null, "The run does not know that its video is on YouTube.");
    Console.WriteLine("PASS cancelling too late says that the video is on YouTube");
  }

  private static void TestPermanentRefusals(string root)
  {
    void Check(int status, string reason, string code, bool canResume)
    {
      using var setup = new Setup(root, "upload-" + reason, Block);
      setup.Server.NextUploadAnswers.Enqueue(FakeYouTube.Refuse(status, reason, "In YouTube's words."));
      if (status == 401)
        setup.Server.NextUploadAnswers.Enqueue(FakeYouTube.Refuse(status, reason, "In YouTube's words."));
      setup.Uploads.Start("run", "Cry", setup.Details);
      YouTubeUploadSnapshot failed = setup.Finish();
      Assert(
        failed.State == YouTubeUploadStates.Failed && failed.ErrorCode == code && failed.CanResume == canResume,
        reason + " ended as " + failed.State + ", " + failed.ErrorCode + ", " + failed.CanResume
      );
      Assert(failed.Message.Contains("In YouTube's words."), "YouTube's own explanation was lost.");
      Assert(setup.Delays.Count == 0, reason + " was tried again.");
      Assert((YouTubeRepository.LoadUnfinished() != null) == canResume, reason + " was kept wrongly.");
      if (code == YouTubeErrors.PermissionMissing)
      {
        Assert(!setup.Link.IsUsable, "The upload lost permission but the link still looked usable.");
        setup.Account.LinkChannel();
        setup.Uploads.Resume(failed.Id);
        Assert(setup.Finish().State == YouTubeUploadStates.Completed, "The upload could not resume with permission.");
      }
    }

    Check(403, "quotaExceeded", YouTubeErrors.QuotaExceeded, true);
    Check(400, "uploadLimitExceeded", YouTubeErrors.UploadLimitReached, true);
    Check(403, "accessNotConfigured", YouTubeErrors.ApiDisabled, true);
    Check(403, "forbidden", YouTubeErrors.Forbidden, true);
    Check(403, "insufficientPermissions", YouTubeErrors.PermissionMissing, true);
    Check(401, "youtubeSignupRequired", YouTubeErrors.ChannelMissing, true);
    Check(400, "invalidTitle", YouTubeErrors.TitleInvalid, false);
    Check(400, "invalidDescription", YouTubeErrors.DescriptionInvalid, false);
    Check(400, "invalidTags", YouTubeErrors.TagsInvalid, false);
    Check(400, "invalidCategoryId", YouTubeErrors.DetailsRejected, false);
    Check(400, "badRequest", YouTubeErrors.UploadRejected, false);
    Console.WriteLine("PASS what YouTube refuses for good is told at once, with its reason");
  }

  private static void TestDailyLimitIsNotWaitedOut(string root)
  {
    foreach (string unit in new[] { "1/d/{project}", null })
    {
      using var setup = new Setup(root, "upload-daily-" + (unit == null ? "text" : "unit"), 2 * Block);
      setup.Server.NextUploadAnswers.Enqueue(
        FakeYouTube.Refuse(
          429,
          "rateLimitExceeded",
          unit == null ? "Quota exceeded for quota metric 'Video Uploads' and limit 'Video Uploads per day'." : "No.",
          unit
        )
      );
      setup.Uploads.Start("run", "Cry", setup.Details);
      YouTubeUploadSnapshot failed = setup.Finish();
      Assert(
        failed.ErrorCode == YouTubeErrors.QuotaExceeded && setup.Delays.Count == 0,
        "The day's limit was treated like a short one: " + failed.ErrorCode
      );
      setup.Uploads.Resume(failed.Id);
      Assert(setup.Finish().State == YouTubeUploadStates.Completed, "The upload could not go on the next day.");
      Assert(setup.Server.Received.SequenceEqual(setup.Video), "The video did not arrive whole.");
    }
    Console.WriteLine("PASS the day's upload limit is told at once and the upload can go on later");
  }

  private static void TestLinkCanExpireOnTheWay(string root)
  {
    using var setup = new Setup(root, "upload-expired", 5 * Block);
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(request =>
    {
      setup.Server.AccessLost = true;
      return FakeYouTube.Refuse(401, "authError")(request);
    });
    setup.Uploads.Start("run", "Cry", setup.Details);
    YouTubeUploadSnapshot failed = setup.Finish();
    Assert(
      failed.State == YouTubeUploadStates.Failed && failed.ErrorCode == YouTubeErrors.LinkExpired && failed.CanResume,
      "An ended link ended the upload as " + failed.State + ", " + failed.ErrorCode
    );
    Assert(setup.Link.Snapshot().Status == YouTubeLinkStatus.Expired, "The channel still looked linked.");
    Assert(
      YouTubeLinkSuite.CodeOf(() => setup.Uploads.Resume(failed.Id)) == YouTubeErrors.LinkExpired,
      "The upload went on without a link."
    );

    setup.Server.AccessLost = false;
    setup.Account.LinkChannel();
    setup.Uploads.Resume(failed.Id);
    Assert(setup.Finish().State == YouTubeUploadStates.Completed, "The upload did not go on after linking again.");
    Assert(setup.Server.Sessions == 1 && setup.Server.Received.SequenceEqual(setup.Video), "It started over.");
    Console.WriteLine("PASS an upload whose link expired goes on after linking again");
  }

  private static void TestUnidentifiedChannelCannotUpload(string root)
  {
    using var setup = new Setup(root, "upload-unidentified", Block);
    YouTubeRepository.SaveChannel(FakeYouTube.ClientId, new YouTubeChannelRecord());
    setup.Link.Restore();
    Assert(
      !setup.Link.IsUsable
        && YouTubeLinkSuite.CodeOf(() => setup.Uploads.Start("run", "Cry", setup.Details)) == YouTubeErrors.LinkExpired
        && YouTubeLinkSuite.CodeOf(() => setup.Link.GetAccessTokenAsync(false, default).Wait())
          == YouTubeErrors.LinkExpired,
      "A link from an older version could upload without a channel name."
    );
    Assert(setup.Server.Sessions == 0 && YouTubeRepository.LoadUnfinished() == null, "An upload started.");
    Console.WriteLine("PASS an older link without a channel identity cannot upload");
  }

  private static void TestChangedOrMissingVideo(string root)
  {
    using var setup = new Setup(root, "upload-changed", 4 * Block);
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(setup.Server.DropAfter(Block, before: () => setup.Uploads.Dispose()));
    string id = setup.Uploads.Start("run", "Cry", setup.Details).Id;
    setup.Uploads.Work.Wait();
    File.AppendAllText(setup.Path, "edited");
    setup.Uploads.Resume(id);
    YouTubeUploadSnapshot changed = setup.Finish();
    Assert(
      changed.ErrorCode == YouTubeErrors.VideoChanged && !changed.CanResume,
      "Two different videos would have been put together: " + changed.ErrorCode
    );

    File.Delete(setup.Path);
    Assert(!RunRepository.Get("run").HasRenderedVideo, "A deleted video was still offered.");
    Assert(
      YouTubeLinkSuite.CodeOf(() => setup.Uploads.Start("run", "Cry", setup.Details)) == YouTubeErrors.VideoMissing,
      "An upload without a video started."
    );
    Assert(
      YouTubeLinkSuite.CodeOf(() => setup.Uploads.Start("other", "Cry", setup.Details)) == YouTubeErrors.VideoMissing,
      "A run without a video could be uploaded."
    );
    Console.WriteLine("PASS a video that changed or is gone is not uploaded");
  }

  private static void TestAnotherChannelStartsOver(string root)
  {
    using var setup = new Setup(root, "upload-other-channel", 4 * Block);
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(setup.Server.DropAfter(Block, before: () => setup.Uploads.Dispose()));
    setup.Uploads.Start("run", "Cry", setup.Details);
    setup.Uploads.Work.Wait();
    UnfinishedUpload unfinished = YouTubeRepository.LoadUnfinished();
    unfinished.ChannelId = "UC-linked-before";
    YouTubeRepository.SaveUnfinished(unfinished);

    YouTubeUploads restarted = setup.CreateUploads();
    restarted.Restore();
    restarted.Resume(unfinished.Id);
    restarted.Work.Wait();
    Assert(restarted.Snapshot().State == YouTubeUploadStates.Completed, "The upload did not finish.");
    Assert(
      setup.Server.Sessions == 2 && setup.Server.Received.SequenceEqual(setup.Video),
      "The video would have gone to the channel that was linked before."
    );
    Console.WriteLine("PASS an upload for another channel starts over on the linked one");
  }

  private static void TestOneUploadAtATime(string root)
  {
    using var setup = new Setup(root, "upload-busy", Block);
    using var hold = new ManualResetEventSlim();
    setup.Server.NextUploadAnswers.Enqueue(async request =>
    {
      await Task.Run(() => hold.Wait());
      return await FakeYouTube.Refuse(403, "quotaExceeded")(request);
    });
    setup.Uploads.Start("run", "Cry", setup.Details);
    string code = YouTubeLinkSuite.CodeOf(() => setup.Uploads.Start("run", "Cry", setup.Details));
    hold.Set();
    setup.Finish();
    Assert(code == YouTubeErrors.UploadBusy, "Two uploads ran at once: " + code);
    setup.Uploads.Start("run", "Cry", setup.Details);
    Assert(setup.Finish().State == YouTubeUploadStates.Completed, "A failed upload blocked the next one.");
    Console.WriteLine("PASS one video uploads at a time");
  }

  private static void TestDeletedRun(string root)
  {
    using var setup = new Setup(root, "upload-deleted-run", 2 * Block);
    setup.Server.NextUploadAnswers.Enqueue(null);
    setup.Server.NextUploadAnswers.Enqueue(
      setup.Server.DropAfter(Block, before: () => Assert(RunRepository.Delete("run"), "The run was not deleted."))
    );
    setup.Uploads.Start("run", "Cry", setup.Details);
    YouTubeUploadSnapshot done = setup.Finish();
    Assert(
      done.State == YouTubeUploadStates.Completed && done.Video.VideoId == "video-1",
      "Deleting the run ended its upload as " + done.State + ", " + done.ErrorCode
    );
    Assert(
      RenderedVideoRepository.Get("run") == null && File.Exists(setup.Path),
      "The run's video was not only forgotten."
    );
    Console.WriteLine("PASS deleting a run while its video uploads still ends with the link");
  }

  private static void TestUnlinkForgetsVideos(string root)
  {
    using var setup = new Setup(root, "upload-unlink", Block);
    setup.Uploads.Start("run", "Cry", setup.Details);
    setup.Finish();
    setup.Uploads.Forget();
    setup.Link.Unlink();
    setup.Link.Work.Wait();
    Assert(setup.Uploads.Snapshot() == null, "The last upload was still shown.");
    Assert(RunRepository.Get("run").YouTubeVideo == null, "A video link stayed after unlinking.");
    Assert(RunRepository.Get("run").HasRenderedVideo, "Unlinking forgot the video on this computer.");
    Assert(
      YouTubeLinkSuite.CodeOf(() => setup.Uploads.Start("run", "Cry", setup.Details)) == YouTubeErrors.NotLinked,
      "An upload started without a channel."
    );
    Console.WriteLine("PASS unlinking forgets what came from YouTube and keeps the video file");
  }

  private static void TestThumbnailFollowsTheVideo(string root)
  {
    using var setup = new Setup(root, "thumbnail", 3 * Block);
    // YouTube does not know the video everywhere yet, then has trouble of its own.
    setup.Server.NextThumbnailAnswers.Enqueue(FakeYouTube.Refuse(404, "videoNotFound"));
    setup.Server.NextThumbnailAnswers.Enqueue(FakeYouTube.Refuse(503, "backendError"));
    setup.Server.NextThumbnailAnswers.Enqueue(FakeYouTube.Refuse(401, "authError"));
    string cancelled = null;
    setup.Uploads.Changed += upload =>
    {
      if (upload.State != YouTubeUploadStates.Finishing)
        return;
      Assert(upload.Video?.VideoId == "video-1", "The video's link was not known yet.");
      Assert(RunRepository.Get("run").YouTubeVideo != null, "The run's link waited for the thumbnail.");
      cancelled = setup.Uploads.Cancel(upload.Id).State;
    };
    YouTubeUploadSnapshot started = setup.Uploads.Start("run", "Cry", setup.Details, setup.Thumbnail);
    Assert(started.Thumbnail.State == YouTubeThumbnailStates.Waiting, "The thumbnail did not wait for the video.");
    YouTubeUploadSnapshot done = setup.Finish();

    Assert(
      done.State == YouTubeUploadStates.Completed && done.Thumbnail.State == YouTubeThumbnailStates.Set,
      "It ended as " + done.State + " with the thumbnail " + done.Thumbnail.State + ", " + done.Thumbnail.ErrorCode
    );
    Assert(setup.Server.Thumbnail.SequenceEqual(setup.Thumbnail.Image), "YouTube got another picture.");
    Assert(setup.Server.Received.SequenceEqual(setup.Video), "The video did not arrive whole.");
    Assert(setup.Server.Log.Last() == "thumbnail" && setup.Delays.Count == 2, "It did not try as expected.");
    Assert(cancelled == YouTubeUploadStates.Finishing, "A video on YouTube could still be cancelled: " + cancelled);
    Assert(CountThumbnails() == 0, "A thumbnail that arrived was kept.");
    Assert(
      setup.Uploads.Thumbnail(done.Id) == setup.Thumbnail && setup.Uploads.Thumbnail("other") == null,
      "The companion could not show the thumbnail."
    );
    Console.WriteLine("PASS a chosen thumbnail follows its video");
  }

  private static void TestVideoArrivesWithoutItsThumbnail(string root)
  {
    void Check(int status, string reason, string code, int delays = 0)
    {
      using var setup = new Setup(root, "thumbnail-" + reason, Block);
      for (int answer = 0; answer <= delays; answer++)
        setup.Server.NextThumbnailAnswers.Enqueue(FakeYouTube.Refuse(status, reason, "In YouTube's words."));
      setup.Uploads.Start("run", "Cry", setup.Details, setup.Thumbnail);
      YouTubeUploadSnapshot done = setup.Finish();
      Assert(
        done.State == YouTubeUploadStates.Completed && done.ErrorCode == null && done.Video != null,
        "A refused thumbnail ended the upload as " + done.State + ", " + done.ErrorCode
      );
      Assert(
        done.Thumbnail.State == YouTubeThumbnailStates.Failed
          && done.Thumbnail.ErrorCode == code
          && done.Thumbnail.Message.Contains("In YouTube's words."),
        reason + " ended as " + done.Thumbnail.State + ", " + done.Thumbnail.ErrorCode
      );
      Assert(setup.Delays.Count == delays, reason + " was tried " + setup.Delays.Count + " more times.");
      Assert(YouTubeRepository.LoadUnfinished() == null, "The upload would come back after a restart.");

      // The person did something about it.
      YouTubeUploadSnapshot again = setup.Uploads.RetryThumbnail(done.Id);
      Assert(
        again.State == YouTubeUploadStates.Completed
          && again.Thumbnail.State is YouTubeThumbnailStates.Sending or YouTubeThumbnailStates.Set,
        "The second try did not start."
      );
      done = setup.Finish();
      Assert(done.Thumbnail.State == YouTubeThumbnailStates.Set, "The second try failed: " + done.Thumbnail.ErrorCode);
      Assert(setup.Server.Sessions == 1, "The video was uploaded again for its thumbnail.");
      Assert(
        YouTubeLinkSuite.CodeOf(() => setup.Uploads.RetryThumbnail(done.Id)) == YouTubeErrors.UploadNotFound,
        "A thumbnail that is there was sent again."
      );
    }

    // A channel that is not verified gets this one.
    Check(403, "forbidden", YouTubeErrors.Forbidden);
    Check(429, "uploadRateLimitExceeded", YouTubeErrors.UploadLimitReached);
    Check(400, "invalidImage", YouTubeErrors.ThumbnailInvalid);
    Check(403, "quotaExceeded", YouTubeErrors.QuotaExceeded);
    Check(503, "backendError", YouTubeErrors.ConnectionLost, delays: 4);
    Console.WriteLine("PASS a video arrives without its thumbnail, which can be sent again");
  }

  private static void TestThumbnailSurvivesARestart(string root)
  {
    using (var setup = new Setup(root, "thumbnail-restart", 4 * Block))
    {
      setup.Server.NextUploadAnswers.Enqueue(null);
      setup.Server.NextUploadAnswers.Enqueue(setup.Server.DropAfter(Block, before: () => setup.Uploads.Dispose()));
      setup.Uploads.Start("run", "Cry", setup.Details, setup.Thumbnail);
      setup.Uploads.Work.Wait();
      YouTubeUploads restarted = setup.CreateUploads();
      restarted.Restore();
      Assert(restarted.Snapshot().Thumbnail.State == YouTubeThumbnailStates.Waiting, "The thumbnail was forgotten.");
      restarted.Resume(restarted.Snapshot().Id);
      restarted.Work.Wait();
      Assert(restarted.Snapshot().Thumbnail.State == YouTubeThumbnailStates.Set, "The thumbnail was not sent.");
      Assert(setup.Server.Thumbnail.SequenceEqual(setup.Thumbnail.Image), "The thumbnail changed on the way.");
    }
    using (var setup = new Setup(root, "thumbnail-late-restart", 2 * Block))
    {
      // The video has arrived, and the game closes before its thumbnail does.
      setup.Server.NextThumbnailAnswers.Enqueue(_ =>
      {
        setup.Uploads.Dispose();
        throw new HttpRequestException("The connection was closed.");
      });
      setup.Uploads.Start("run", "Cry", setup.Details, setup.Thumbnail);
      setup.Uploads.Work.Wait();
      YouTubeUploads restarted = setup.CreateUploads();
      restarted.Restore();
      YouTubeUploadSnapshot waiting = restarted.Snapshot();
      Assert(
        waiting.State == YouTubeUploadStates.Interrupted
          && waiting.CanResume
          && waiting.Video?.VideoId == "video-1"
          && waiting.UploadedBytes == waiting.TotalBytes
          && waiting.Thumbnail.State == YouTubeThumbnailStates.Waiting,
        "A thumbnail that was still missing was forgotten: " + waiting.State
      );
      int before = setup.Server.Log.Count;
      restarted.Resume(waiting.Id);
      restarted.Work.Wait();
      YouTubeUploadSnapshot done = restarted.Snapshot();
      Assert(
        done.State == YouTubeUploadStates.Completed && done.Thumbnail.State == YouTubeThumbnailStates.Set,
        "The thumbnail did not follow after the restart: " + done.State + ", " + done.Thumbnail.State
      );
      Assert(
        setup.Server.Log.Skip(before).SequenceEqual(new[] { "thumbnail" }),
        "The video was touched again: " + string.Join(", ", setup.Server.Log.Skip(before))
      );
      Assert(CountThumbnails() == 0 && YouTubeRepository.LoadUnfinished() == null, "Something was left behind.");
    }
    using (var setup = new Setup(root, "thumbnail-given-up", 2 * Block))
    {
      setup.Server.NextThumbnailAnswers.Enqueue(_ =>
      {
        setup.Uploads.Dispose();
        throw new HttpRequestException("The connection was closed.");
      });
      setup.Uploads.Start("run", "Cry", setup.Details, setup.Thumbnail);
      setup.Uploads.Work.Wait();
      YouTubeUploads restarted = setup.CreateUploads();
      restarted.Restore();
      YouTubeUploadSnapshot done = restarted.Cancel(restarted.Snapshot().Id);
      Assert(
        done.State == YouTubeUploadStates.Completed && done.Video != null && done.Thumbnail == null && !done.CanResume,
        "Giving up a waiting thumbnail ended as " + done.State
      );
      Assert(CountThumbnails() == 0 && YouTubeRepository.LoadUnfinished() == null, "It would come back.");
    }
    using (var setup = new Setup(root, "thumbnail-cancelled", 4 * Block))
    {
      setup.Server.NextUploadAnswers.Enqueue(null);
      setup.Server.NextUploadAnswers.Enqueue(setup.Server.DropAfter(Block, before: () => setup.Uploads.Dispose()));
      setup.Uploads.Start("run", "Cry", setup.Details, setup.Thumbnail);
      setup.Uploads.Work.Wait();
      setup.Uploads.Cancel(setup.Uploads.Snapshot().Id);
      Assert(CountThumbnails() == 0, "A cancelled upload left its thumbnail behind.");
      setup.Uploads.Start("run", "Cry", setup.Details);
      YouTubeUploadSnapshot done = setup.Finish();
      Assert(done.Thumbnail == null && setup.Server.Thumbnail == null, "Another upload got the old thumbnail.");
    }
    Console.WriteLine("PASS a thumbnail survives closing the game");
  }

  private static void TestThumbnailRules()
  {
    byte[] Picture(int size, params byte[] signature)
    {
      var picture = new byte[size];
      new Random(size).NextBytes(picture);
      signature.CopyTo(picture, 0);
      return picture;
    }
    string Refused(byte[] picture) => YouTubeLinkSuite.CodeOf(() => VideoThumbnail.Read(picture));

    Assert(VideoThumbnail.Read(Picture(64, 0x89, 0x50, 0x4E, 0x47)).ContentType == "image/png", "A PNG was refused.");
    Assert(Refused(Picture(64, 0x47, 0x49, 0x46)) == YouTubeErrors.ThumbnailInvalid, "A GIF passed.");
    Assert(Refused(new byte[] { 0xFF }) == YouTubeErrors.ThumbnailInvalid, "One byte passed.");
    byte[] largest = Picture(VideoThumbnail.MaximumBytes, 0xFF, 0xD8, 0xFF);
    Assert(VideoThumbnail.Read(largest).Image.SequenceEqual(largest), "It was not kept as it is.");

    // The companion hands it over in pieces.
    var inbox = new ThumbnailInbox();
    string Add(string id, byte[] picture, int from, int to) =>
      YouTubeLinkSuite.CodeOf(() => inbox.Add(id, from, Convert.ToBase64String(picture[from..to])));
    string Take(string id) => YouTubeLinkSuite.CodeOf(() => inbox.Take(id));
    byte[] small = Picture(100, 0xFF, 0xD8, 0xFF);
    Assert(inbox.Take(null) == null && inbox.Take("") == null, "A thumbnail is not required.");
    Assert(Take("a") == YouTubeErrors.ThumbnailInvalid, "A thumbnail that never came was used.");
    for (int from = 0; from < largest.Length; from += 1 << 20)
      Assert(Add("a", largest, from, from + (1 << 20)) == null, "A piece was refused.");
    Assert(inbox.Take("a").Image.SequenceEqual(largest), "The pieces were put together wrongly.");
    Assert(Take("a") == YouTubeErrors.ThumbnailInvalid, "A thumbnail was used twice.");
    Assert(Add("b", small, 0, 40) == null, "A new picture was refused.");
    Assert(Add("b", small, 50, 100) == YouTubeErrors.ThumbnailInvalid, "A missing piece was not noticed.");
    Assert(Add("c", small, 40, 100) == YouTubeErrors.ThumbnailInvalid, "Two pictures were put together.");
    Assert(Add("d", small, 0, 100) == null && Take("b") == YouTubeErrors.ThumbnailInvalid, "An older one stayed.");
    Assert(inbox.Take("d").Image.SequenceEqual(small), "The newest one was lost.");
    Assert(
      YouTubeLinkSuite.CodeOf(() => inbox.Add("e", 0, "not base64!")) == YouTubeErrors.ThumbnailInvalid,
      "Broken text passed."
    );
    Assert(Add("f", largest, 0, largest.Length) == null, "The largest thumbnail was refused.");
    Assert(
      YouTubeLinkSuite.CodeOf(() => inbox.Add("f", largest.Length, "AAAA")) == YouTubeErrors.ThumbnailInvalid
        && Take("f") == YouTubeErrors.ThumbnailInvalid,
      "Too large a thumbnail passed."
    );
    Console.WriteLine("PASS a thumbnail arrives whole or not at all");
  }

  private static int CountThumbnails()
  {
    using SqliteConnection connection = Database.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM youtube_unfinished_thumbnails";
    return Convert.ToInt32(command.ExecuteScalar());
  }

  private static void TestDetailsRules()
  {
    VideoDetails Details(Action<VideoDetails> change)
    {
      var details = NewDetails();
      change(details);
      return details;
    }
    string Code(Action<VideoDetails> change) => YouTubeLinkSuite.CodeOf(() => VideoDetailsRules.Check(Details(change)));

    Assert(Code(_ => { }) == null, "Good details were refused.");
    Assert(Code(details => details.Title = new string('a', 100)) == null, "YouTube's longest title was refused.");
    Assert(Code(details => details.Title = new string('a', 101)) == YouTubeErrors.TitleInvalid, "Too long.");
    Assert(Code(details => details.Title = " ") == YouTubeErrors.TitleInvalid, "An empty title passed.");
    Assert(Code(details => details.Title = "a < b") == YouTubeErrors.TitleInvalid, "A bracket passed.");
    Assert(Code(details => details.Description = "") == null, "A description is not required.");
    Assert(Code(details => details.Description = new string('가', 1666)) == null, "4,998 bytes were refused.");
    Assert(Code(details => details.Description = new string('가', 1667)) == YouTubeErrors.DescriptionInvalid, "5,001.");
    Assert(Code(details => details.Description = "<b>") == YouTubeErrors.DescriptionInvalid, "A bracket passed.");
    Assert(Code(details => details.Tags = Array.Empty<string>()) == null, "Tags are not required.");
    Assert(VideoDetailsRules.TagsLength(new[] { "a", "b c" }) == 7, "Commas and quotes count too.");
    Assert(Code(details => details.Tags = new[] { new string('a', 501) }) == YouTubeErrors.TagsInvalid, "Too long.");
    Assert(Code(details => details.Tags = new[] { "" }) == YouTubeErrors.TagsInvalid, "An empty tag passed.");
    Assert(Code(details => details.Privacy = "secret") == YouTubeErrors.DetailsRejected, "Unknown visibility.");
    Assert(Code(details => details.CategoryId = "Gaming") == YouTubeErrors.DetailsRejected, "Unknown category.");
    Console.WriteLine("PASS YouTube's limits are checked before anything is sent");
  }

  private static void TestTransferRate()
  {
    var rate = new TransferRate();
    rate.Add(TimeSpan.Zero, 1000);
    rate.Add(TimeSpan.FromSeconds(1), 2000);
    Assert(rate.BytesPerSecond == null, "A guess after one second.");
    for (int second = 2; second <= 30; second++)
      rate.Add(TimeSpan.FromSeconds(second), 1000 + second * 1000 * (second > 15 ? 2 : 1));
    Assert(rate.BytesPerSecond is > 1900 and < 2100, "The last seconds did not count most: " + rate.BytesPerSecond);
    rate.Reset();
    Assert(rate.BytesPerSecond == null, "The past was remembered.");
    Console.WriteLine("PASS the upload speed follows the last seconds");
  }

  private static void TestExistingDatabaseGainsVideoTables(string root)
  {
    using var setup = new Setup(root, "upload-old-database", Block);
    using SqliteConnection connection = Database.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    // A database from the first builds with this feature keeps its video.
    command.CommandText =
      @"ALTER TABLE rendered_videos DROP COLUMN frame_rate; ALTER TABLE youtube_unfinished_uploads DROP COLUMN video_id;
ALTER TABLE youtube_unfinished_uploads DROP COLUMN started_at_utc; ALTER TABLE youtube_channels DROP COLUMN refreshed_at_utc;
ALTER TABLE youtube_videos DROP COLUMN channel_id; ALTER TABLE youtube_videos DROP COLUMN refreshed_at_utc;
DROP TABLE youtube_unfinished_thumbnails;
INSERT INTO youtube_videos VALUES('run','video-1','Cry','private','Guhyeon','2026-12-23T00:00:00.0000000Z');
INSERT INTO youtube_unfinished_uploads VALUES('run','upload','Cry','UC-test','a.mp4',1,'2026-12-23','{}',NULL,0);";
    command.ExecuteNonQuery();
    TUFReplay.Activity.Migrations.ActivitySchema.Ensure(connection);
    Assert(
      RenderedVideoRepository.Get("run") is { FrameRate: null, Width: 1920 }
        && YouTubeRepository.LoadChannel(FakeYouTube.ClientId).Handle == "@guhyeon"
        && YouTubeRepository.LoadVideo("run") is { VideoId: "video-1", ChannelId: null, ChannelTitle: "Guhyeon" }
        && YouTubeRepository.LoadUnfinished().StartedAtUtc > DateTime.UtcNow.AddMinutes(-1),
      "A database from an earlier build broke."
    );
    command.CommandText =
      @"DROP TABLE rendered_videos; DROP TABLE youtube_channels; DROP TABLE youtube_videos;
DROP TABLE youtube_unfinished_uploads; DROP TABLE youtube_unfinished_thumbnails;";
    command.ExecuteNonQuery();
    TUFReplay.Activity.Migrations.ActivitySchema.Ensure(connection);
    TUFReplay.Activity.Migrations.ActivitySchema.Ensure(connection);
    Assert(RunRepository.Get("run") is { HasRenderedVideo: false, YouTubeVideo: null }, "An older database broke.");
    command.CommandText = "PRAGMA user_version;";
    Assert(Convert.ToInt32(command.ExecuteScalar()) == 1, "Older builds could no longer open the database.");
    Console.WriteLine("PASS existing activity databases gain the video tables in place");
  }

  private static VideoDetails NewDetails() =>
    new()
    {
      Title = "[ADOFAI] 노래 “Quote” – 99.87% 🎵",
      Description = "First line\n\n  Two spaces, a tab\tand 한국어.\n",
      Tags = new[] { "ADOFAI", "A Dance of Fire and Ice", "얼불춤" },
      CategoryId = "20",
      Privacy = "unlisted",
    };

  internal sealed class FakePause : IUploadPause
  {
    private int _paused;
    private Action _whilePlaying;
    public bool Used;

    public bool IsPaused => Volatile.Read(ref _paused) != 0;

    public void Begin(Action whilePlaying)
    {
      Used = true;
      _whilePlaying = whilePlaying;
      Volatile.Write(ref _paused, 1);
    }

    public Task WaitAsync(CancellationToken cancellation)
    {
      _whilePlaying();
      Volatile.Write(ref _paused, 0);
      return Task.CompletedTask;
    }
  }

  private sealed class Setup : IDisposable
  {
    public readonly YouTubeLinkSuite.Setup Account;
    public readonly FakePause Pause = new();
    public readonly List<TimeSpan> Delays = new();
    public readonly List<string> States = new();
    public readonly byte[] Video;
    public readonly string Path;
    public readonly YouTubeUploads Uploads;
    public bool ProgressNeverWentBack = true;
    private readonly TimeSpan? _progressEvery;
    private long _furthest;

    public Setup(string root, string name, int size, TimeSpan? progressEvery = null)
    {
      _progressEvery = progressEvery;
      Account = new YouTubeLinkSuite.Setup(root, name);
      Account.LinkChannel();
      using (SqliteConnection connection = Database.OpenConnection())
      using (SqliteCommand command = connection.CreateCommand())
      {
        command.CommandText =
          @"INSERT INTO app_sessions(id,started_at_utc,recorder_utc_offset_minutes) VALUES('app','2026-12-23T00:00:00Z',0);
INSERT INTO levels(id,identity_key,source_kind,adofai_path,first_seen_at_utc,last_seen_at_utc)
VALUES('level','local:test',0,'test.adofai','2026-12-23T00:00:00Z','2026-12-23T00:00:00Z');
INSERT INTO level_sessions(id,level_id,app_session_id,opened_at_utc) VALUES('visit','level','app','2026-12-23T00:00:00Z');";
        command.ExecuteNonQuery();
      }
      RunRepository.Save(
        new RunRecord
        {
          Id = "run",
          LevelSessionId = "visit",
          StartedAtUtc = "2026-12-23T00:00:00Z",
          Result = "cleared",
        }
      );
      Video = new byte[size];
      new Random(size).NextBytes(Video);
      Path = System.IO.Path.Combine(root, name + ".mp4");
      File.WriteAllBytes(Path, Video);
      Assert(RenderedVideoRepository.Save("run", Path, 1920, 1080, 60), "The rendered video was not remembered.");
      Assert(RenderedVideoRepository.Get("run").FrameRate == 60, "The video's frame rate was not remembered.");
      Assert(!RenderedVideoRepository.Save("missing", Path, 1920, 1080, 60), "A video was kept for no run.");
      Uploads = CreateUploads();
      Uploads.Changed += upload =>
      {
        lock (States)
        {
          if (States.Count == 0 || States[^1] != upload.State)
            States.Add(upload.State);
          ProgressNeverWentBack &= upload.UploadedBytes >= _furthest;
          _furthest = upload.UploadedBytes;
        }
      };
    }

    public VideoDetails Details { get; } = NewDetails();
    public VideoThumbnail Thumbnail { get; } = VideoThumbnail.Read(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 });
    public FakeYouTube Server => Account.Server;
    public YouTubeLink Link => Account.Link;

    public YouTubeUploads CreateUploads() =>
      new(
        Link,
        new ResumableUpload(Account.Api, Link.GetAccessTokenAsync, Pause, Delay, 2 * Block),
        new ThumbnailUpload(Account.Api, Link.GetAccessTokenAsync, Pause, Delay),
        _progressEvery
      );

    private Task Delay(TimeSpan delay, CancellationToken cancellation)
    {
      Delays.Add(delay);
      return Task.CompletedTask;
    }

    public YouTubeUploadSnapshot Finish()
    {
      Assert(Uploads.Work.Wait(TimeSpan.FromSeconds(30)), "The upload did not end.");
      return Uploads.Snapshot();
    }

    public void Dispose()
    {
      Uploads.Dispose();
      Account.Dispose();
    }
  }
}
