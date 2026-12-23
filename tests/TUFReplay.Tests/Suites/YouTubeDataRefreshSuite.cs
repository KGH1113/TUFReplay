using System.Net;
using System.Net.Http;
using Microsoft.Data.Sqlite;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using TUFReplay.Activity.Tracking;
using TUFReplay.Shared.Database;
using TUFReplay.YouTube.Auth;
using TUFReplay.YouTube.Models;
using TUFReplay.YouTube.Repositories;
using TUFReplay.YouTube.Retention;
using static TestFixture;

// What TUFReplay remembers from YouTube is read again in time, or forgotten.
internal static class YouTubeDataRefreshSuite
{
  internal static void RunAll(string root)
  {
    TestStoredDataIsReadAgain(root);
    TestYoungDataIsLeftAlone(root);
    TestManyVideosAreAskedForTogether(root);
    TestWhatCannotBeReadIsForgotten(root);
    TestEndedLinkIsNoticedAndForgotten(root);
    TestChannelThatStaysPrivate(root);
    TestVideosOfAnotherChannel(root);
    TestUnclearAnswersDeleteNothing(root);
    TestRefusedTokenIsRenewed(root);
    TestChangesWhileYouTubeIsAsked(root);
    TestPlayingComesFirst(root);
    TestChecksGoOnUntilTheGameCloses(root);
    TestAnotherGoogleProjectsChannelIsForgotten(root);
  }

  private static void TestStoredDataIsReadAgain(string root)
  {
    using var setup = new Setup(root, "refresh", "renamed", "same", "deleted");
    setup.Server.ChannelTitle = "New name";
    setup.Server.Videos["renamed"] = setup.OnYouTube("Another title", "public");
    setup.Server.Videos.Remove("deleted");
    setup.Age(8);
    var told = new List<YouTubeLinkSnapshot>();
    setup.Link.Changed += told.Add;

    List<string> changedRuns = setup.Check();

    Assert(
      Video("renamed") is { Title: "Another title", Privacy: "public", ChannelTitle: "New name" },
      "A video that changed on YouTube still looked like before."
    );
    Assert(Video("same").Title == "Title of same", "A video that did not change was damaged.");
    Assert(Video("deleted") == null, "A video that is gone from YouTube was still offered.");
    Assert(
      setup.Link.Snapshot() is { Status: YouTubeLinkStatus.Linked, Channel: { Title: "New name", Id: "UC-test" } },
      "The channel kept its old name."
    );
    Assert(YouTubeRepository.LoadChannel(FakeYouTube.ClientId).Title == "New name", "The new name was not saved.");
    Assert(told.Count == 1 && changedRuns.SequenceEqual(new string[] { null }), "The companion was told wrongly.");
    Assert(setup.Questions == "videos 3", "YouTube was asked wrongly: " + setup.Questions);

    int channelReads = setup.Server.ChannelReads;
    Assert(setup.Check().Count == 0 && told.Count == 1, "Nothing changed, but the companion was told.");
    Assert(
      setup.Questions == "videos 3" && setup.Server.ChannelReads == channelReads,
      "YouTube was asked again right away: " + setup.Questions
    );

    // Everything is a week older again, and now only one video changes.
    setup.Age(8);
    setup.Server.Videos["same"] = setup.OnYouTube("Changed too", "private");
    Assert(setup.Check().SequenceEqual(new[] { "run-same" }), "The companion had to load more than the one run.");
    Assert(told.Count == 1, "The channel stayed the same, but the companion was told.");
    Console.WriteLine("PASS the channel and the videos are read again and follow what changed on YouTube");
  }

  private static void TestYoungDataIsLeftAlone(string root)
  {
    using var setup = new Setup(root, "refresh-young", "video");
    setup.Age(6);
    int reads = setup.Account.Store.Reads;
    int requests = setup.Server.ChannelReads;
    Assert(setup.Check().Count == 0, "Something changed without a reason.");
    Assert(
      setup.Questions == "" && setup.Server.ChannelReads == requests && setup.Account.Store.Reads == reads,
      "YouTube or the credential store was asked before its time."
    );
    Console.WriteLine("PASS nothing is asked before its time");
  }

  private static void TestManyVideosAreAskedForTogether(string root)
  {
    using var setup = new Setup(
      root,
      "refresh-many",
      Enumerable.Range(0, 120).Select(index => "video-" + index).ToArray()
    );
    setup.Age(10);
    setup.Server.Videos.Remove("video-77");
    // The connection breaks after the first fifty, which are not asked for a second time.
    setup.Server.NextVideoAnswers.Enqueue(null);
    setup.Server.NextVideoAnswers.Enqueue(_ => throw new HttpRequestException("The connection was closed."));
    setup.Check();
    Assert(
      setup.Questions == "videos 50, videos 50, videos 50, videos 20",
      "The videos were asked for as " + setup.Questions
    );
    Assert(setup.Delays.SequenceEqual(new[] { TimeSpan.FromMinutes(1) }), "The lost connection was not waited out.");
    Assert(CountVideos() == 119 && Video("video-77") == null, "One of many videos got lost.");
    Console.WriteLine("PASS many videos are asked for fifty at a time, each once");
  }

  private static void TestWhatCannotBeReadIsForgotten(string root)
  {
    using var setup = new Setup(root, "refresh-offline", "video");
    setup.Server.Offline = true;
    setup.Age(29);
    Assert(setup.Check().Count == 0, "Something was forgotten before its time.");
    Assert(
      setup.Delays.SequenceEqual(new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5) }),
      "YouTube was not given another chance."
    );
    Assert(Video("video") != null && setup.Link.Snapshot().Channel.Title != null, "It was forgotten too early.");

    setup.Age(31);
    var told = new List<YouTubeLinkSnapshot>();
    setup.Link.Changed += told.Add;
    Assert(setup.Check().SequenceEqual(new string[] { null }), "The companion still shows the video.");
    Assert(CountVideos() == 0, "A video was kept for more than thirty days.");
    YouTubeLinkSnapshot link = setup.Link.Snapshot();
    Assert(
      link.Status == YouTubeLinkStatus.Linked && told.Count == 1 && link.Channel is { Id: null, Title: null },
      "The channel's name was kept for more than thirty days, or the link was lost."
    );
    string database = setup.Account.DatabaseText();
    Assert(
      !database.Contains("yt3.ggpht.com") && YouTubeRepository.LoadChannel(FakeYouTube.ClientId).Id == null,
      "Something of the channel stayed on the disk."
    );
    Assert(setup.Check().Count == 0 && told.Count == 1, "Forgetting the same again was told again.");

    setup.Server.Offline = false;
    setup.Check();
    Assert(setup.Link.Snapshot().Channel.Handle == "@guhyeon", "The link did not get its channel's name back.");
    Console.WriteLine("PASS what could not be read for thirty days is forgotten, and the link stays");
  }

  private static void TestEndedLinkIsNoticedAndForgotten(string root)
  {
    using var setup = new Setup(root, "refresh-ended", "video");
    using YouTubeLink restarted = setup.Restart();
    setup.Server.AccessLost = true;
    setup.Age(8);
    setup.Check(restarted);
    Assert(
      restarted.Snapshot() is { Status: YouTubeLinkStatus.Expired, Channel.Handle: "@guhyeon" },
      "A link that was ended at Google still looked fine."
    );
    Assert(setup.Account.Store.Secret == null && Video("video") != null, "Too much or too little was forgotten.");

    setup.Age(31);
    setup.Check(restarted);
    Assert(
      restarted.Snapshot() is { Status: YouTubeLinkStatus.Unlinked, Channel: null, ErrorCode: null },
      "An ended link's channel was kept for more than thirty days."
    );
    Assert(
      CountVideos() == 0 && YouTubeRepository.LoadChannel(FakeYouTube.ClientId) == null,
      "An ended link's data was kept for more than thirty days."
    );
    Console.WriteLine("PASS a link that was ended at Google is noticed, and its data goes in time");
  }

  private static void TestChannelThatStaysPrivate(string root)
  {
    using var setup = new Setup(root, "refresh-private", "video");
    setup.Server.GrantedScopes = YouTubeOAuthClient.UploadScope;
    setup.Account.LinkChannel();
    setup.Age(8);
    int reads = setup.Account.Store.Reads;
    Assert(setup.Check().Count == 0, "Something changed without a reason.");
    Assert(setup.Link.Snapshot().Status == YouTubeLinkStatus.Linked, "A link that works was ended.");
    setup.Check();
    Assert(setup.Questions == "" && setup.Delays.Count == 0, "YouTube was asked for what it may not tell.");
    Assert(setup.Account.Store.Reads == reads, "The link was checked more than once a week.");

    setup.Age(31);
    setup.Check();
    Assert(
      CountVideos() == 0 && setup.Link.Snapshot().Status == YouTubeLinkStatus.Linked,
      "A video that cannot be read again was kept, or the link was lost with it."
    );
    Console.WriteLine("PASS without seeing the channel, uploads work and videos are forgotten after thirty days");
  }

  private static void TestVideosOfAnotherChannel(string root)
  {
    using var setup = new Setup(root, "refresh-switched", "private", "public", "mine");
    setup.Server.Videos["private"] = setup.OnYouTube("Title of private", "private");
    setup.Server.Videos["public"] = setup.OnYouTube("Renamed", "public");
    setup.Server.ChannelId = "UC-second";
    setup.Server.ChannelTitle = "Second channel";
    setup.Account.LinkChannel();
    setup.Server.Videos.Remove("mine");
    Execute("UPDATE youtube_videos SET channel_id='UC-second' WHERE video_id='mine'");
    setup.Age(8);
    setup.Check();
    Assert(Video("public").Title == "Renamed", "A video everyone can see was not read again.");
    Assert(Video("private") != null, "A video that is only hidden from the new channel was forgotten too early.");
    Assert(Video("mine") == null, "The new channel's deleted video was still offered.");

    setup.Age(31);
    setup.Server.Videos["public"] = setup.OnYouTube("Renamed twice", "public");
    setup.Check();
    Assert(
      Video("public").Title == "Renamed twice" && Video("private") == null,
      "What the new channel cannot see was kept for more than thirty days."
    );
    Console.WriteLine("PASS videos of a channel that was linked before stay while they can be read");
  }

  private static void TestUnclearAnswersDeleteNothing(string root)
  {
    using var setup = new Setup(root, "refresh-unclear", "video");
    foreach (
      var answer in new Func<HttpRequestMessage, Task<HttpResponseMessage>>[]
      {
        _ => Answer("{}"),
        _ => Answer("{\"items\":[]}"),
        _ => Answer("<html>Sign in to the hotel's network</html>"),
        FakeYouTube.Refuse(503, "backendError"),
        FakeYouTube.Refuse(403, "quotaExceeded"),
        FakeYouTube.Refuse(500, "internalError"),
      }
    )
    {
      setup.Age(20);
      for (int tries = 0; tries < 3; tries++)
        setup.Server.NextVideoAnswers.Enqueue(answer);
      Assert(setup.Check().Count == 0 && Video("video") != null, "An unclear answer deleted a video.");
      Assert(setup.Link.Snapshot().Status == YouTubeLinkStatus.Linked, "An unclear answer ended the link.");
      setup.Server.NextVideoAnswers.Clear();
    }

    setup.Age(20);
    setup.Server.Videos.Clear();
    Assert(setup.Check().Count == 1 && Video("video") == null, "A video that YouTube no longer finds stayed.");

    static Task<HttpResponseMessage> Answer(string body) =>
      Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    Console.WriteLine("PASS a video is only forgotten when YouTube clearly has it no more");
  }

  private static void TestRefusedTokenIsRenewed(string root)
  {
    using var setup = new Setup(root, "refresh-token", "video");
    setup.Age(8);
    setup.Server.Videos["video"] = setup.OnYouTube("Renamed", "unlisted");
    setup.Server.NextVideoAnswers.Enqueue(FakeYouTube.Refuse(401, "authError"));
    setup.Check();
    Assert(setup.Server.Refreshes == 1 && Video("video").Title == "Renamed", "A refused token was not renewed.");

    setup.Age(8);
    setup.Server.NextVideoAnswers.Enqueue(FakeYouTube.Refuse(401, "authError"));
    setup.Server.NextVideoAnswers.Enqueue(FakeYouTube.Refuse(401, "authError"));
    setup.Check();
    Assert(
      setup.Link.Snapshot().Status == YouTubeLinkStatus.Expired && setup.Server.Refreshes == 2,
      "A link that YouTube keeps refusing still looked fine."
    );
    Console.WriteLine("PASS a refused token is renewed once before the link counts as ended");
  }

  private static void TestChangesWhileYouTubeIsAsked(string root)
  {
    using var setup = new Setup(root, "refresh-race", "video", "other");
    setup.Age(8);
    Func<HttpRequestMessage, Task<HttpResponseMessage>> Meanwhile(Action change) =>
      _ =>
      {
        change();
        setup.Server.NextVideoAnswers.Clear();
        return Task.FromResult(
          new HttpResponseMessage(HttpStatusCode.OK)
          {
            Content = new StringContent(
              "{\"kind\":\"youtube#videoListResponse\",\"items\":[{\"id\":\"video\",\"snippet\":{\"title\":\"Late\"},\"status\":{\"privacyStatus\":\"public\"}}]}"
            ),
          }
        );
      };

    // The run gets a new video while YouTube still answers about the old one.
    setup.Server.NextVideoAnswers.Enqueue(
      Meanwhile(() => Execute("UPDATE youtube_videos SET video_id='newer',title='Newer' WHERE run_id='run-video'"))
    );
    setup.Check();
    Assert(YouTubeRepository.LoadVideo("run-video").Title == "Newer", "An old answer changed the run's new video.");

    // Another channel is linked meanwhile.
    Execute(
      "INSERT INTO youtube_videos SELECT 'run-other','other','Title','private',NULL,uploaded_at_utc,'UC-test',NULL FROM youtube_videos LIMIT 1"
    );
    setup.Age(8);
    YouTubeChannelRecord known = setup.Link.Snapshot().Channel;
    setup.Server.NextVideoAnswers.Enqueue(
      Meanwhile(() =>
      {
        setup.Server.ChannelId = "UC-second";
        setup.Server.ChannelTitle = "Second channel";
        setup.Account.LinkChannel();
      })
    );
    setup.Check();
    Assert(Video("other") != null, "The old channel's answer deleted a video under the new one.");
    setup.Link.Refresh(known, new YouTubeChannelRecord { Id = "UC-test", Title = "Late" });
    Assert(
      setup.Link.Snapshot().Channel.Title == "Second channel"
        && YouTubeRepository.LoadChannel(FakeYouTube.ClientId).Id == "UC-second",
      "A late answer brought the old channel back."
    );

    // The channel is unlinked meanwhile.
    setup.Age(8);
    known = setup.Link.Snapshot().Channel;
    setup.Server.NextVideoAnswers.Enqueue(
      Meanwhile(() =>
      {
        setup.Link.Unlink();
        setup.Link.Work.Wait();
      })
    );
    setup.Check();
    setup.Link.Refresh(known, new YouTubeChannelRecord { Id = "UC-second", Title = "Late" });
    Assert(
      CountVideos() == 0
        && setup.Link.Snapshot().Status == YouTubeLinkStatus.Unlinked
        && YouTubeRepository.LoadChannel(FakeYouTube.ClientId) == null,
      "A late answer brought back what unlinking had deleted."
    );
    Console.WriteLine("PASS an answer that comes too late changes nothing");
  }

  private static void TestPlayingComesFirst(string root)
  {
    using var setup = new Setup(root, "refresh-playing", "video");
    setup.Age(8);
    int before = setup.Server.ChannelReads;
    int during = -1;
    setup.Pause.Begin(() => during = setup.Server.ChannelReads);
    setup.Check();
    Assert(during == before && setup.Questions == "videos 1", "YouTube was asked while the player was playing.");
    Console.WriteLine("PASS the refresh waits until the player is done");
  }

  private static void TestChecksGoOnUntilTheGameCloses(string root)
  {
    using var setup = new Setup(root, "refresh-loop", "video");
    setup.Age(8);
    var waits = new List<TimeSpan>();
    using var third = new ManualResetEventSlim();
    using var refresh = new StoredDataRefresh(
      setup.Link,
      setup.Account.Api,
      setup.Pause,
      async (wait, cancellation) =>
      {
        lock (waits)
          waits.Add(wait);
        if (waits.Count == 2)
          // Even one that fails does not end the checks.
          throw new InvalidOperationException("Expected by the test.");
        if (waits.Count == 3)
        {
          third.Set();
          await Task.Delay(Timeout.Infinite, cancellation);
        }
      }
    );
    refresh.Start();
    Assert(third.Wait(TimeSpan.FromSeconds(30)), "The checks stopped.");
    refresh.Dispose();
    Thread.Sleep(50);
    Assert(
      waits.SequenceEqual(new[] { TimeSpan.FromMinutes(1), TimeSpan.FromHours(12), TimeSpan.FromHours(12) }),
      "The checks came at the wrong times: " + string.Join(", ", waits)
    );
    Assert(setup.Questions == "videos 1", "The first check did not happen.");
    Console.WriteLine("PASS checks start soon after the game and end with it");
  }

  private static void TestAnotherGoogleProjectsChannelIsForgotten(string root)
  {
    using var setup = new Setup(root, "refresh-moved", "video");
    using YouTubeLink moved = setup.Account.CreateLink("another-client");
    using YouTubeLink none = setup.Account.CreateLink(null);
    moved.Restore();
    setup.Age(31);
    setup.Server.Offline = true;
    setup.Check(moved);
    Assert(
      YouTubeRepository.LoadChannel(FakeYouTube.ClientId) == null && CountVideos() == 0,
      "A channel linked with an earlier Google project was kept for good."
    );
    setup.Check(none);
    Assert(setup.Questions == "" && none.Snapshot().Channel == null, "A build without a client ID asked YouTube.");
    Console.WriteLine("PASS a channel linked through an earlier Google project is forgotten in time");
  }

  private static YouTubeVideoRecord Video(string id) => YouTubeRepository.LoadVideo("run-" + id);

  private static int CountVideos()
  {
    using SqliteConnection connection = Database.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM youtube_videos";
    return Convert.ToInt32(command.ExecuteScalar());
  }

  private static void Execute(string sql)
  {
    using SqliteConnection connection = Database.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = sql;
    command.ExecuteNonQuery();
  }

  /// <summary>A linked channel with one run for each video, named "run-" and the video's ID.</summary>
  private sealed class Setup : IDisposable
  {
    public readonly YouTubeLinkSuite.Setup Account;
    public readonly YouTubeUploadSuite.FakePause Pause = new();
    public readonly List<TimeSpan> Delays = new();
    private readonly int _linked;

    public Setup(string root, string name, params string[] videos)
    {
      Account = new YouTubeLinkSuite.Setup(root, name);
      Account.LinkChannel();
      Execute(
        @"INSERT INTO app_sessions(id,started_at_utc,recorder_utc_offset_minutes) VALUES('app','2026-12-23T00:00:00Z',0);
INSERT INTO levels(id,identity_key,source_kind,adofai_path,first_seen_at_utc,last_seen_at_utc)
VALUES('level','local:test',0,'test.adofai','2026-12-23T00:00:00Z','2026-12-23T00:00:00Z');
INSERT INTO level_sessions(id,level_id,app_session_id,opened_at_utc) VALUES('visit','level','app','2026-12-23T00:00:00Z');"
      );
      int index = 0;
      foreach (string video in videos)
      {
        RunRepository.Save(
          new RunRecord
          {
            Id = "run-" + video,
            LevelSessionId = "visit",
            RunIndex = index++,
            StartedAtUtc = "2026-12-23T00:00:00Z",
            Result = "cleared",
          }
        );
        YouTubeRepository.SaveVideo(
          new YouTubeVideoRecord
          {
            RunId = "run-" + video,
            VideoId = video,
            Title = "Title of " + video,
            Privacy = "unlisted",
            ChannelId = Server.ChannelId,
            ChannelTitle = Server.ChannelTitle,
            UploadedAtUtc = YouTubeRepository.Text(DateTime.UtcNow),
          }
        );
        Server.Videos[video] = OnYouTube("Title of " + video, "unlisted");
      }
      _linked = Server.Log.Count;
    }

    public FakeYouTube Server => Account.Server;
    public YouTubeLink Link => Account.Link;

    /// <summary>Every question about videos so far.</summary>
    public string Questions => string.Join(", ", Server.Log.Skip(_linked).Where(entry => entry.StartsWith("videos")));

    public FakeYouTube.FakeVideo OnYouTube(string title, string privacy) =>
      new(title, privacy, Server.ChannelId, Server.ChannelTitle);

    public YouTubeLink Restart()
    {
      YouTubeLink link = Account.CreateLink(FakeYouTube.ClientId);
      link.Restore();
      return link;
    }

    /// <summary>Lets everything look as if YouTube had last told it so many days ago.</summary>
    public void Age(int days)
    {
      string time = "'" + YouTubeRepository.Text(DateTime.UtcNow.AddDays(-days)) + "'";
      Execute("UPDATE youtube_channels SET linked_at_utc=" + time + ",refreshed_at_utc=NULL");
      // Also as it is after an earlier refresh.
      Execute("UPDATE youtube_videos SET refreshed_at_utc=" + time);
    }

    /// <summary>Runs one check and returns the runs the companion was told about; null means all.</summary>
    public List<string> Check(YouTubeLink link = null)
    {
      var changed = new List<string>();
      void Changed(string runId) => changed.Add(runId);
      Delays.Clear();
      ActivityChanges.Changed += Changed;
      try
      {
        using var refresh = new StoredDataRefresh(
          link ?? Link,
          Account.Api,
          Pause,
          (delay, _) =>
          {
            Delays.Add(delay);
            return Task.CompletedTask;
          }
        );
        Assert(refresh.CheckAsync(default).Wait(TimeSpan.FromSeconds(30)), "The check did not end.");
      }
      finally
      {
        ActivityChanges.Changed -= Changed;
      }
      return changed;
    }

    public void Dispose() => Account.Dispose();
  }
}
