using System;
using System.Collections.Concurrent;
using TUFReplay.ModApi.Diagnostics;
using TUFReplay.ModApi.Mapping;
using TUFReplay.ModApi.Playback;
using TUFReplay.ModApi.Providers;
using TUFReplay.ModApi.Recording;

namespace TUFReplay;

/// <summary>
/// How overlay, key-viewer and other mods take part in TUFReplay's recordings and replays.
/// A mod registers a provider object from its own assembly, and TUFReplay calls its public
/// methods by name, so neither mod references the other. Every method is optional:
/// <code>
///   // Recording: a state as each run starts and events during it, typed by the mod's own classes.
///   TState CaptureRunState()                                   // or Task&lt;TState&gt;; the value as the run starts
///   TState UpgradeRunState(TOldState old)                      // any number; reads older runs
///   TEvent UpgradeRunEvent(TOldEvent old)                      // any number; reads older runs' events
///   // During the run: ReplayApi.GetEventStore(id).AddEvent(e) adds an event at that time;
///   // ReplayApi.IsRecording says whether a run records now.
///
///   // Replay: the same calls whether a run is played in the game or rendered to video.
///   void   OnReplayBegin(bool render)                          // or ()
///   void   OnReplayState(TState state, long ticks)             // the start value, after begin and each seek
///   void   OnReplayEvent(TEvent e, long ticks)                 // one per event type, at the event's time
///   void   OnReplayClock(long ticks)                           // every frame
///   void   OnReplayKey(KeyCode key, int? nativeKey, bool down, long ticks)
///   void   OnReplayKeyCount(KeyCode key, int? nativeKey, int presses, long ticks)  // after a seek
///   void   OnReplayKeyState(KeyCode key, int? nativeKey, bool down, long ticks)  // no new press
///   void   OnReplayEnd()
///
///   // Render only: what the video shows.
///   IEnumerable&lt;Canvas&gt; GetReplayCanvases()                 // or Canvas
///   void   OnBeforeFrameCapture()
///   void   OnAfterFrameCapture()
///   void   AddReplayOverlayVideos(Action&lt;string, RectInt, RectInt&gt; add)  // after the last frame, often off the main thread
/// </code>
/// During a replay, take keys from <c>OnReplayKey</c> and time from <c>OnReplayClock</c> instead
/// of live input and real time. Every call is on Unity's main thread. See docs/replay-api/.
/// Consumers resolve this type by reflection instead of referencing TUFReplay.dll.
/// </summary>
public static class ReplayApi
{
  /// <summary>
  /// Changes only when an existing member or provider method changes its meaning or is removed.
  /// 2: <c>OnReplayBegin</c> no longer takes the state; <c>OnReplayState</c>,
  /// <c>OnReplayEvent</c>, <c>UpgradeRunEvent</c>, <see cref="GetEventStore"/> and
  /// <see cref="IsRecording"/> were added.
  /// </summary>
  public const int ApiVersion = 2;

  /// <summary>The largest start value or event saved with a run, in UTF-8 bytes of JSON.</summary>
  public const int MaxStateBytes = RunStateValueWriter.MaxBytes;

  private static readonly ConcurrentDictionary<string, ReplayEventStore> EventStores = new ConcurrentDictionary<
    string,
    ReplayEventStore
  >(StringComparer.Ordinal);

  /// <summary>
  /// True while a run records: from when TUFReplay asks for the start values
  /// (<c>CaptureRunState</c>) until the run is saved or dropped, the fail screen included. Only
  /// then does <see cref="ReplayEventStore.AddEvent"/> take events, so check it before building
  /// one. False in replays and renders.
  /// </summary>
  public static bool IsRecording => RunStateCapture.Current != null;

  /// <summary>
  /// True between <c>OnReplayBegin</c> and <c>OnReplayEnd</c>: while TUFReplay plays a run in the
  /// game or renders one to video.
  /// </summary>
  public static bool IsReplaying => ReplaySessions.Active != null;

  /// <summary>True while the run being replayed is rendered to video.</summary>
  public static bool IsRendering => ReplaySessions.Active?.Render != null;

  /// <summary>The id of the run being replayed, or null.</summary>
  public static string ReplayRunId => ReplaySessions.Active?.RunId;

  /// <summary>
  /// The replay clock in 100-ns ticks (<c>TimeSpan.TicksPerSecond</c> per second), from 0 when
  /// the replay began. In a render it is the video's time; in the game, real time. It never goes
  /// back during a replay. 0 outside one.
  /// </summary>
  public static long ReplayTicks => ReplaySessions.Active?.Ticks ?? 0;

  /// <summary>The video's width in pixels while a replay is rendered, otherwise 0.</summary>
  public static int RenderWidth => ReplaySessions.Active?.Render?.Width ?? 0;

  /// <summary>The video's height in pixels while a replay is rendered, otherwise 0.</summary>
  public static int RenderHeight => ReplaySessions.Active?.Render?.Height ?? 0;

  /// <summary>The video's frames per second while a replay is rendered, otherwise 0.</summary>
  public static int RenderFps => ReplaySessions.Active?.Render?.VideoFps ?? 0;

  /// <summary>
  /// True while a replay is rendered by a renderer that lays providers' videos over the finished
  /// video, so <c>AddReplayOverlayVideos</c> will be called. Set from <c>OnReplayBegin</c> on.
  /// </summary>
  public static bool RenderTakesOverlayVideos => ReplaySessions.Active?.Render?.TakesOverlayVideos ?? false;

  /// <summary>
  /// The FFmpeg executable TUFReplay shares with the renderer while a replay is rendered, for
  /// writing overlay videos. Null outside a render or when FFmpeg is not installed.
  /// </summary>
  public static string RenderFfmpegPath => ReplaySessions.Active?.Render?.FfmpegPath;

  /// <summary>
  /// The event store of the provider registered under <paramref name="id"/>: the mod's own place
  /// in each recorded run, where it adds events while the run records. Ask once and keep it; the
  /// same id always gives the same store, and the provider may register before or after.
  /// Returns null if the id is invalid; the reason is written to the mod log.
  /// </summary>
  public static ReplayEventStore GetEventStore(string id)
  {
    if (id != null && EventStores.TryGetValue(id, out ReplayEventStore store))
      return store;
    string problem = ReplayProviders.IdProblem(id);
    if (problem != null)
    {
      ModApiLog.Write("[ReplayApi] No event store was given: " + problem);
      return null;
    }
    return EventStores.GetOrAdd(id, key => new ReplayEventStore(key));
  }

  /// <summary>
  /// Registers <paramref name="provider"/> under <paramref name="id"/>, replacing a provider
  /// registered under the same id. Returns false if the id or provider is invalid; the reason
  /// is written to the mod log. Register from Unity's main thread, and retry when TUFReplay
  /// loads after your mod.
  /// </summary>
  /// <param name="id">A stable id, saved with every run when the provider has a state or events, such as <c>"MyMod"</c>.</param>
  /// <param name="provider">An object with any of the methods above.</param>
  public static bool Register(string id, object provider) => ReplayProviders.Register(id, provider);

  /// <summary>Removes the provider registered under <paramref name="id"/>. Saved runs keep its states and events.</summary>
  public static void Unregister(string id) => ReplayProviders.Unregister(id);

  public static bool IsRegistered(string id) => ReplayProviders.IsRegistered(id);
}
