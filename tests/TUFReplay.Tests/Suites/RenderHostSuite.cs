using System.Reflection;
using System.Reflection.Emit;
using Newtonsoft.Json.Linq;
using TUFReplay.ModApi.Playback;
using TUFReplay.Replay.Export;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Rendering;
using UnityEngine;
using static TestFixture;

// TUFReplay replays renders as OrbitRender's host: it reads its own recording bundle back and
// tells OrbitRender only where the level is and which media to compose.
internal static class RenderHostSuite
{
  internal static void RunAll(string root)
  {
    ReadsTheBundleItWrote(root);
    PlaysHitsAtTheirRecordedAngles();
    FinishesOnlyTheLastHitOnItsOwnTile();
    DeliversKeysAtTheirRecordedTimes();
    TellsOrbitRenderAbsoluteMediaPaths(root);
    RefusesMediaOutsideTheBundle(root);
    LeavesTheCameraItDrawsOutOfTheRequest(root);
    FollowsOrbitRenderFinishingInTheBackground();
    RefusesAnOrbitRenderOlderThanTheMinimum();
    FollowsAnOrbitRenderThatUpdatedItself();
    FailedRunsRecordTheFailScreen(root);
    LimitsOnlyTheClearScreen();
    KeepsTheRecordedSpeedMultiplier(root);
    KeepsTheRecordedHitLimit(root);
    GivesOrbitRenderOverlayVideosAsJson();
    Console.WriteLine("TUFReplay render host tests passed.");
  }

  private static void PlaysHitsAtTheirRecordedAngles()
  {
    using var reader = new StringReader(
      RecordingCsvReader.HitsHeader
        + "\n400000,45,-0.125,0,0,0,0,0.875,1,0,0,0,Perfect"
        + "\n400000,46,-0.125,0,0,0,0,1.125,1,0,0,0,Perfect"
        + "\n900000,47,0,0,0,1,0,1,1,1,0,0,Midspin"
        + "\n900000,48,0.125,0,0,0,0,1.125,1,0,0,1,Perfect\n"
    );
    RecordedHitEvent[] hits = RecordingCsvReader.ReadHits(reader);
    ReplayHitContext hit = hits[2].ToContext(14);
    Assert(
      hit.CurrentFloorID == 47 && hit.IsAuto && hit.MidspinInfiniteMargin && hit.ResolvedHitMargin == 14,
      "The render lost the midspin's recorded state when passing it to the replay player."
    );
    var played = new List<int>();
    // The first position is the frame's starting planet. Each switch reveals the next one.
    var sequence = new ReplayHitSequence<Queue<ReplayHitPosition>>(
      hits.Length,
      i => hits[i].Position,
      planets => planets.Peek(),
      (planets, i) =>
      {
        planets.Dequeue();
        played.Add(hits[i].FloorId);
        return true;
      }
    );
    HitContextTickResult Tick(params ReplayHitPosition[] planets) =>
      sequence.Tick(new Queue<ReplayHitPosition>(planets));

    var first = new ReplayHitPosition(45, 0, ReplayHitPosition.RelativeAngle(0.875, 1, clockwise: true));
    var waiting = new ReplayHitPosition(46, 0, ReplayHitPosition.RelativeAngle(1.25, 1, clockwise: false));
    Assert(Tick(first, waiting).PlayedCount == 1, "A shared timestamp skipped the next planet's orbit.");
    Assert(!Tick(waiting).PlayedAny && sequence.NextIndex == 1, "The next planet switched before its angle.");

    var second = new ReplayHitPosition(46, 0, ReplayHitPosition.RelativeAngle(1.125, 1, clockwise: false));
    var midspin = new ReplayHitPosition(47, 0, 0);
    var beforeTransition = new ReplayHitPosition(48, 0, 0.5);
    Assert(Tick(second, midspin, beforeTransition).PlayedCount == 2, "A later timestamp delayed a due midspin.");
    Assert(Tick(new ReplayHitPosition(48, 2, 0.5)).HasError, "A skipped freeroam section went undetected.");
    Assert(Tick(new ReplayHitPosition(48, 1, 0.125)).PlayedCount == 1, "The pending section's hit was lost.");
    Assert(sequence.Finished && played.SequenceEqual(new[] { 45, 46, 47, 48 }), "Hits changed order or repeated.");
  }

  private static void FinishesOnlyTheLastHitOnItsOwnTile()
  {
    var sequence = new ReplayHitSequence<ReplayHitPosition>(
      2,
      i => new ReplayHitPosition(45 + i, 1, 0),
      position => position,
      (_, _) => true
    );
    Assert(
      !sequence.Tick(new ReplayHitPosition(45, 1, -0.2), finishLastHit: true).PlayedAny,
      "The end of gameplay advanced an earlier hit before its angle."
    );
    Assert(sequence.Tick(new ReplayHitPosition(45, 1, 0)).PlayedCount == 1, "The first hit did not play.");
    Assert(
      !sequence.Tick(new ReplayHitPosition(46, 0, 0), finishLastHit: true).PlayedAny,
      "The last hit crossed a freeroam boundary."
    );
    var lastFrame = new ReplayHitPosition(46, 1, -0.001);
    Assert(!sequence.Tick(lastFrame).PlayedAny, "The last hit ran early during ordinary playback.");
    Assert(
      sequence.Tick(lastFrame, finishLastHit: true).PlayedCount == 1 && sequence.Finished,
      "The recorded end preempted the final hit on its own tile."
    );
  }

  private static void DeliversKeysAtTheirRecordedTimes()
  {
    using var reader = new StringReader(
      RecordingCsvReader.InputsHeader + "\n-1000,A,1,0\n200000,A,0,1\n200000,B,1,2\n"
    );
    var cursor = new ReplayEventCursor(RecordingCsvReader.ReadInputs(reader));
    var keys = new List<RecordedKeyEvent>();
    cursor.AdvanceInputsTo(-1000, keys.Add);
    cursor.AdvanceInputsTo(199999, keys.Add);
    Assert(keys.Count == 1 && keys[0].Down, "A countdown key was lost or released early.");
    cursor.AdvanceInputsTo(200000, keys.Add);
    cursor.AdvanceInputsTo(200000, keys.Add);
    Assert(keys.Count == 3 && !keys[1].Down && keys[2].Key == "B", "Equal-time keys changed order or repeated.");
  }

  private static void GivesOrbitRenderOverlayVideosAsJson()
  {
    var videos = new[]
    {
      new ReplayOverlayVideo(
        "Mod.Hand",
        "/cache/hand.mov",
        new RectInt(30, 30, 585, 180),
        new RectInt(40, 860, 585, 180)
      ),
      new ReplayOverlayVideo("Mod.Foot", "/cache/foot.mov", new RectInt(0, 0, 400, 100), new RectInt(-10, 0, 200, 50)),
    };
    JArray json = JArray.Parse(RenderReplayHost.OverlayVideosJson(videos));
    Assert(json.Count == 2, "Not every overlay video reached OrbitRender.");
    JObject hand = (JObject)json[0];
    Assert(
      (string)hand["path"] == "/cache/hand.mov"
        && (int)hand["source"]["x"] == 30
        && (int)hand["source"]["y"] == 30
        && (int)hand["source"]["width"] == 585
        && (int)hand["source"]["height"] == 180
        && (int)hand["target"]["x"] == 40
        && (int)hand["target"]["y"] == 860
        && (int)hand["target"]["width"] == 585
        && (int)hand["target"]["height"] == 180,
      "An overlay video's path or rectangles did not reach OrbitRender."
    );
    Assert(
      (string)json[1]["path"] == "/cache/foot.mov" && (int)json[1]["target"]["x"] == -10,
      "Overlay videos lost their order or a target partly outside the video."
    );
    Assert(
      hand.Properties().Select(property => property.Name).SequenceEqual(new[] { "path", "source", "target" }),
      "OrbitRender was sent overlay video fields it does not read."
    );
    Assert(RenderReplayHost.OverlayVideosJson(Array.Empty<ReplayOverlayVideo>()) == "[]", "No videos must be [].");
    Console.WriteLine("PASS OrbitRender gets overlay videos as paths with source and target pixels");
  }

  private static void LimitsOnlyTheClearScreen()
  {
    var replay = new ReplayManifest
    {
      Result = "cleared",
      WonTimeUs = 1_000_000,
      TerminalTimeUs = 120_000_000,
    };
    Assert(replay.RenderEnding(2, 5) == (6_000_000L, 0d), "Long idle tail exceeded the limit.");
    Assert(replay.RenderEnding(2, 0) == (1_000_000L, 0d), "Zero limit lost the clear boundary.");
    Assert(replay.RenderEnding(2, null) == (120_000_000L, 2d), "Unlimited cut the recorded tail.");
    replay.TerminalTimeUs = 4_500_000;
    Assert(replay.RenderEnding(2, 5) == (4_500_000L, 1.5d), "Extra wait exceeded the limit.");
    Assert(replay.RenderEnding(1, 5) == (4_500_000L, 1d), "Short tail was extended.");
    replay.WonTimeUs = null;
    replay.Result = "failed";
    Assert(replay.RenderEnding(2, 0) == (4_500_000L, 2d), "Clear limit shortened a failed run.");
  }

  private static void ReadsTheBundleItWrote(string root)
  {
    RecordingBundle bundle = RecordingBundle.Load(WriteBundle(root, "read", media: null));
    Assert(
      bundle.Inputs.Length == 3 && bundle.Inputs[0].Key == "A" && bundle.Inputs[0].Down,
      "Recorded keys were not read."
    );
    Assert(bundle.Hits.Length == 1 && bundle.Hits[0].Margin == "Perfect", "Recorded hits were not read.");
    Assert(bundle.Manifest.Replay.TerminalTimeUs == 2_000_000, "The end of the recording was not read.");
    Console.WriteLine("PASS the render host reads the recording bundle TUFReplay exports");
  }

  private static void TellsOrbitRenderAbsoluteMediaPaths(string root)
  {
    var media = new JObject
    {
      ["webcam"] = new JObject { ["path"] = "media/camera.mp4", ["offsetMs"] = 12 },
      ["microphone"] = new JObject { ["path"] = "media/microphone.wav", ["volume"] = 1.5 },
    };
    string manifest = WriteBundle(root, "media", media);
    RecordingBundle bundle = RecordingBundle.Load(manifest);
    JObject request = JObject.Parse(
      RenderJobCoordinator.HostedRequestJson(bundle, new OrbitRenderOptions { OutputDirectory = "/videos" })
    );
    string directory = Path.GetDirectoryName(Path.GetFullPath(manifest));
    Assert((string)request["levelPath"] == "/levels/test.adofai", "The level path did not reach OrbitRender.");
    Assert(
      (int)request["startTile"] == 3 && (double)request["gameInputOffsetMs"] == 15,
      "Replay timing did not reach OrbitRender."
    );
    Assert((long)request["wonTimeUs"] == 1_500_000, "The clear time did not reach OrbitRender.");
    Assert(
      (string)request["media"]["webcam"]["path"] == Path.Combine(directory, "media", "camera.mp4")
        && (int)request["media"]["webcam"]["offsetMs"] == 12,
      "The camera did not reach OrbitRender with an absolute path and its settings."
    );
    Assert(
      (string)request["media"]["microphone"]["path"] == Path.Combine(directory, "media", "microphone.wav"),
      "The microphone did not reach OrbitRender with an absolute path."
    );
    Assert((string)request["options"]["outputDirectory"] == "/videos", "The render options did not reach OrbitRender.");
    Assert(
      request["inputsFile"] == null && request["recordingId"] == null,
      "OrbitRender was sent recording data it no longer reads."
    );
    Console.WriteLine("PASS OrbitRender gets the level, timing and absolute media paths, not the recording");
  }

  // A camera the host draws during the render must not reach OrbitRender, or it would compose it
  // again over the finished video and encode the whole picture twice.
  private static void LeavesTheCameraItDrawsOutOfTheRequest(string root)
  {
    var media = new JObject
    {
      ["webcam"] = new JObject { ["path"] = "media/camera.mp4" },
      ["microphone"] = new JObject { ["path"] = "media/microphone.wav" },
    };
    RecordingBundle bundle = RecordingBundle.Load(WriteBundle(root, "drawn camera", media));
    JObject request = JObject.Parse(
      RenderJobCoordinator.HostedRequestJson(bundle, new OrbitRenderOptions(), webcamDrawnByHost: true)
    );
    Assert(request["media"]["webcam"] == null, "OrbitRender was given the camera the host draws.");
    Assert(request["media"]["microphone"] != null, "The microphone no longer reached OrbitRender.");
    var cameraOnly = new JObject { ["webcam"] = new JObject { ["path"] = "media/camera.mp4" } };
    RecordingBundle onlyCamera = RecordingBundle.Load(WriteBundle(root, "drawn camera only", cameraOnly));
    JObject bare = JObject.Parse(
      RenderJobCoordinator.HostedRequestJson(onlyCamera, new OrbitRenderOptions(), webcamDrawnByHost: true)
    );
    Assert(
      bare["media"] == null || bare["media"].Type == JTokenType.Null,
      "A render with only a host-drawn camera still asked OrbitRender to compose media."
    );
    Console.WriteLine("PASS the camera the host draws stays out of OrbitRender's request");
  }

  // OrbitRender finishes in the background and says how far it is, so the web's bar keeps moving
  // through the minutes of waiting for key viewers and composing.
  private static void FollowsOrbitRenderFinishingInTheBackground()
  {
    OrbitRenderResult composing = OrbitRenderClient.Parse(
      "{\"ok\":true,\"job\":{\"id\":\"j\",\"state\":\"finishing\",\"progress\":1,"
        + "\"finishingStage\":\"composing\",\"finishingProgress\":0.5}}"
    );
    Assert(
      composing.Ok && composing.Job.FinishingStage == "composing" && composing.Job.FinishingProgress == 0.5,
      "OrbitRender's finishing stage and progress were not read."
    );
    Assert(
      Math.Abs(RenderJobCoordinator.FinishingShare(composing.Job) - 0.5) < 1e-9,
      "The composition's progress did not move the bar."
    );
    OrbitRenderResult waiting = OrbitRenderClient.Parse(
      "{\"ok\":true,\"job\":{\"id\":\"j\",\"state\":\"finishing\",\"finishingStage\":\"overlays\"}}"
    );
    Assert(
      waiting.Job.FinishingProgress == null && RenderJobCoordinator.FinishingShare(waiting.Job) == 0,
      "Waiting for key viewer videos moved the bar."
    );
    OrbitRenderResult older = OrbitRenderClient.Parse("{\"ok\":true,\"job\":{\"id\":\"j\",\"state\":\"finishing\"}}");
    Assert(
      older.Job.FinishingStage == null && RenderJobCoordinator.FinishingShare(older.Job) == 0,
      "An OrbitRender that does not report its finish broke the bar."
    );
    Console.WriteLine("PASS the web follows OrbitRender's background finish");
  }

  // OrbitRender 2.8 and 2.9 both have RenderApi 3, so the mod's version decides.
  private static void RefusesAnOrbitRenderOlderThanTheMinimum()
  {
    Assert(
      OrbitRenderClient.IsOlderThanMinimum(new Version("2.8.3"))
        && OrbitRenderClient.IsOlderThanMinimum(new Version("2.8.3.0")),
      "OrbitRender 2.8.3 was taken as new enough."
    );
    Assert(
      !OrbitRenderClient.IsOlderThanMinimum(new Version(OrbitRenderClient.MinimumVersion))
        && !OrbitRenderClient.IsOlderThanMinimum(new Version("2.9.1"))
        && !OrbitRenderClient.IsOlderThanMinimum(new Version("2.10.0"))
        && !OrbitRenderClient.IsOlderThanMinimum(new Version("3.0.0")),
      "A new enough OrbitRender was taken as too old."
    );
    Assert(!OrbitRenderClient.IsOlderThanMinimum(null), "An unknown OrbitRender version was taken as too old.");
    Console.WriteLine("PASS an OrbitRender older than the minimum is refused");
  }

  // OrbitRender updates itself while the game is open. Both versions are loaded then, and the old one is off.
  private static void FollowsAnOrbitRenderThatUpdatedItself()
  {
    Type old = LoadOrbitRender();
    Type updated = LoadOrbitRender();
    static string Problem(Type api, string version) =>
      OrbitRenderClient.Resolve(api?.Assembly, version == null ? null : new Version(version))?.Code;
    try
    {
      Assert(Problem(null, null) == "renderer_missing", "A game without OrbitRender could make videos.");
      Assert(Problem(old, "2.8.3") == "renderer_version_unsupported", "An old OrbitRender could make videos.");
      Assert(Problem(updated, "3.0.1") == null, "TUFReplay kept the version of the OrbitRender before the update.");

      Assert(Problem(old, "2.9.2") == null, "A running OrbitRender could not make videos.");
      old.GetField("Running").SetValue(null, false);
      Assert(Problem(old, "2.9.2") == "renderer_unavailable", "An OrbitRender that is off could make videos.");
      Assert(Problem(null, "3.0.1") == "renderer_missing", "An OrbitRender that is being replaced could make videos.");
      Assert(Problem(updated, "3.0.1") == null, "TUFReplay kept asking the OrbitRender from before the update.");
    }
    finally
    {
      OrbitRenderClient.Resolve(null, null);
    }
    Console.WriteLine("PASS TUFReplay follows an OrbitRender that updated itself");
  }

  /// <summary>Loads one more OrbitRender beside the others, like Unity Mod Manager does. Returns its RenderApi.</summary>
  private static Type LoadOrbitRender()
  {
    const MethodAttributes isStatic = MethodAttributes.Public | MethodAttributes.Static;
    TypeBuilder api = AssemblyBuilder
      .DefineDynamicAssembly(new AssemblyName("OrbitRender"), AssemblyBuilderAccess.Run)
      .DefineDynamicModule("OrbitRender")
      .DefineType("OrbitRender.RenderApi", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
    api.DefineField(
        "ApiVersion",
        typeof(int),
        FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal
      )
      .SetConstant(OrbitRenderClient.RequiredApiVersion);
    FieldBuilder running = api.DefineField("Running", typeof(bool), FieldAttributes.Public | FieldAttributes.Static);
    MethodBuilder isAvailable = api.DefineMethod("get_IsAvailable", isStatic, typeof(bool), Type.EmptyTypes);
    ILGenerator read = isAvailable.GetILGenerator();
    read.Emit(OpCodes.Ldsfld, running);
    read.Emit(OpCodes.Ret);
    api.DefineProperty("IsAvailable", PropertyAttributes.None, typeof(bool), null).SetGetMethod(isAvailable);
    foreach (
      (string name, Type[] arguments) in new[]
      {
        ("StartHostedReplay", new[] { typeof(string), typeof(object) }),
        ("ReadStatus", new[] { typeof(string) }),
        ("Cancel", new[] { typeof(string) }),
      }
    )
    {
      ILGenerator answer = api.DefineMethod(name, isStatic, typeof(string), arguments).GetILGenerator();
      answer.Emit(OpCodes.Ldnull);
      answer.Emit(OpCodes.Ret);
    }
    Type loaded = api.CreateType();
    loaded.GetField("Running").SetValue(null, true);
    return loaded;
  }

  private static void RefusesMediaOutsideTheBundle(string root)
  {
    var media = new JObject { ["webcam"] = new JObject { ["path"] = "../outside.mp4" } };
    RecordingBundle bundle = RecordingBundle.Load(WriteBundle(root, "escape", media));
    AssertThrows<RecordingFormatException>(
      () => RenderJobCoordinator.HostedRequestJson(bundle, new OrbitRenderOptions()),
      "A media path outside the bundle was sent to OrbitRender."
    );
    Console.WriteLine("PASS media paths outside the bundle are refused");
  }

  // A failed run dies at failedTimeUs and records the fail screen up to terminalTimeUs. Older
  // failed recordings end at the death.
  private static void FailedRunsRecordTheFailScreen(string root)
  {
    RecordingBundle failed = RecordingBundle.Load(
      WriteBundle(root, "failed", media: null, replay => Fail(replay, failedTimeUs: 600_000))
    );
    Assert(
      failed.Manifest.Replay.DeathTimeUs == 600_000 && failed.Manifest.Replay.GameplayEndTimeUs == 600_000,
      "A failed run did not die at its recorded fail time."
    );
    Assert(failed.Inputs.Last().TimeUs == 1_500_000, "Keys recorded on the fail screen were not read.");
    JObject request = JObject.Parse(RenderJobCoordinator.HostedRequestJson(failed, new OrbitRenderOptions()));
    Assert((long)request["wonTimeUs"] == 600_000, "OrbitRender did not follow real time after the death.");

    RecordingBundle older = RecordingBundle.Load(
      WriteBundle(root, "failed-older", media: null, replay => Fail(replay, failedTimeUs: null))
    );
    Assert(
      older.Manifest.Replay.DeathTimeUs == 2_000_000 && older.Manifest.Replay.GameplayEndTimeUs == null,
      "An older failed recording did not die at its end."
    );

    AssertThrows<RecordingFormatException>(
      () => RecordingBundle.Load(WriteBundle(root, "cleared-fail", media: null, replay => replay["failedTimeUs"] = 1)),
      "A cleared run with a fail time was accepted."
    );
    AssertThrows<RecordingFormatException>(
      () => RecordingBundle.Load(WriteBundle(root, "late-fail", media: null, replay => Fail(replay, 2_500_000))),
      "A fail time after the end of the recording was accepted."
    );

    var timeline = new RenderTimeline(1_000_000, 1.5, 600_000);
    Assert(
      timeline.ReplayToOutput(600_000) == 1_400_000 && timeline.ReplayToOutput(1_600_000) == 2_400_000,
      "The video did not follow real time after the death."
    );
    Assert(timeline.OutputToReplay(2_400_000) == 1_600_000, "Video time did not map back past the death.");
    Console.WriteLine("PASS failed runs die at the fail time and keep the fail screen");
  }

  // The game shows the speed multiplier, like the editor's Ctrl+Space speed, after the level
  // name. Replays and renders use the recorded one, not the one set when they start.
  private static void KeepsTheRecordedSpeedMultiplier(string root)
  {
    Assert(RecordedSpeedMultiplier.From(100, 0.75f, 0.75f) == 0.75f, "A Ctrl+Space run lost its speed.");
    Assert(
      Math.Abs(RecordedSpeedMultiplier.From(80, 0.8f * 0.75f, 0.75f) - 0.75f) < 1e-6f,
      "A Ctrl+Space run on a pitched level lost its speed."
    );
    Assert(
      RecordedSpeedMultiplier.From(100, 0.9f, 1f) == 0.9f,
      "A practice-mode run, recorded with multiplier 1 by older versions, lost its slower speed."
    );
    Assert(
      RecordedSpeedMultiplier.From(null, 0.75f, 0.75f) == 0.75f,
      "A run without the level's pitch did not use its recorded multiplier."
    );
    Assert(RecordedSpeedMultiplier.From(null, null, null) == 1f, "A run without speeds did not play at 1x.");
    Assert(
      RecordedSpeedMultiplier.From(new ReplayMetadata { levelPitchPercent = 100, effectivePitch = 0.95f }) == 0.95f,
      "Replay metadata did not give the recorded multiplier."
    );

    RecordingBundle practice = RecordingBundle.Load(
      WriteBundle(root, "speed", media: null, replay => replay["speedMultiplier"] = 0.75)
    );
    Assert(practice.Manifest.Replay.SpeedMultiplier == 0.75, "The render did not read the recorded multiplier.");
    RecordingBundle older = RecordingBundle.Load(WriteBundle(root, "speed-older", media: null));
    Assert(older.Manifest.Replay.SpeedMultiplier == null, "An older bundle got a multiplier it never had.");
    AssertThrows<RecordingFormatException>(
      () => RecordingBundle.Load(WriteBundle(root, "speed-zero", media: null, replay => replay["speedMultiplier"] = 0)),
      "A zero speed multiplier was accepted."
    );
    Console.WriteLine("PASS replays and renders keep the recorded speed multiplier");
  }

  // A press the limit refused stays on its tile, so a render needs the limit the run was played with.
  private static void KeepsTheRecordedHitLimit(string root)
  {
    foreach (string limit in new[] { "None", "PerfectsOnly", "PurePerfectOnly" })
    {
      RecordingBundle played = RecordingBundle.Load(
        WriteBundle(root, "limit-" + limit, media: null, replay => replay["hitMarginLimit"] = limit)
      );
      Assert(played.Manifest.Replay.HitMarginLimit == limit, "The render did not read the recorded hit limit.");
    }
    RecordingBundle older = RecordingBundle.Load(WriteBundle(root, "limit-older", media: null));
    Assert(older.Manifest.Replay.HitMarginLimit == null, "An older bundle got a hit limit it never had.");
    AssertThrows<RecordingFormatException>(
      () =>
        RecordingBundle.Load(
          WriteBundle(root, "limit-unknown", media: null, replay => replay["hitMarginLimit"] = "Unknown")
        ),
      "An unknown hit limit was accepted."
    );
    Console.WriteLine("PASS renders keep the recorded hit limit");
  }

  private static void Fail(JObject replay, long? failedTimeUs)
  {
    replay["result"] = "failed";
    replay.Remove("wonTimeUs");
    if (failedTimeUs.HasValue)
      replay["failedTimeUs"] = failedTimeUs.Value;
  }

  private static string WriteBundle(string root, string name, JObject media, Action<JObject> replay = null)
  {
    string directory = Path.Combine(root, "render-host-" + name);
    Directory.CreateDirectory(directory);
    File.WriteAllText(
      Path.Combine(directory, "inputs.csv"),
      RecordingCsvReader.InputsHeader + "\n-1000,A,1,0\n500000,A,0,1\n1500000,A,1,2\n"
    );
    File.WriteAllText(
      Path.Combine(directory, "hits.csv"),
      RecordingCsvReader.HitsHeader + "\n400000,1,0.5,0,0,0,0,1.25,3.14,0,0,0,Perfect\n"
    );
    var manifest = new JObject
    {
      ["schemaVersion"] = 1,
      ["recordingId"] = "run-" + name,
      ["level"] = new JObject { ["path"] = "/levels/test.adofai" },
      ["replay"] = new JObject
      {
        ["gameplayStartSongPosition"] = 1.0,
        ["effectivePitch"] = 1.0,
        ["gameInputOffsetMs"] = 15,
        ["noFailMode"] = false,
        ["judgmentSystem"] = "ModernClassic",
        ["startTile"] = 3,
        ["result"] = "cleared",
        ["wonTimeUs"] = 1_500_000,
        ["terminalTimeUs"] = 2_000_000,
      },
      ["inputsFile"] = "inputs.csv",
      ["hitsFile"] = "hits.csv",
    };
    replay?.Invoke((JObject)manifest["replay"]);
    if (media != null)
      manifest["media"] = media;
    string path = Path.Combine(directory, "manifest.json");
    File.WriteAllText(path, manifest.ToString());
    return path;
  }
}
