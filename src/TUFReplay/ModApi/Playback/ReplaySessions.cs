using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using TUFReplay.ModApi.Diagnostics;
using TUFReplay.ModApi.Mapping;
using TUFReplay.ModApi.Models;
using TUFReplay.ModApi.Providers;
using UnityEngine;

namespace TUFReplay.ModApi.Playback;

/// <summary>
/// The replay mods see through <see cref="ReplayApi"/>, whether TUFReplay plays it in the game or
/// renders it to video. One session runs at a time; beginning another ends the previous one.
/// Every call happens on the Unity main thread, and per-frame calls allocate nothing.
/// </summary>
internal static class ReplaySessions
{
  private const int MaxReportedFailures = 3;

  private static volatile ReplaySession _active;

  public static ReplaySession Active => _active;

  /// <summary>The session clock now: video time in a render, real time in the game. 0 without a session.</summary>
  public static long NowTicks
  {
    get
    {
      ReplaySession session = _active;
      if (session == null)
        return 0;
      return session.Render != null ? session.Ticks : session.ElapsedTicks;
    }
  }

  /// <summary>
  /// Begins a session: calls each provider's <c>OnReplayBegin</c>, then hands it the run's start
  /// value through <c>OnReplayState</c>. The events added during the run follow through
  /// <see cref="AdvanceEvents(long, long)"/>. <paramref name="render"/> is null for a replay
  /// played in the game.
  /// </summary>
  public static ReplaySession Begin(string runId, ReplayRender render, StoredRunStates saved)
  {
    End(_active);
    saved ??= StoredRunStates.Empty;
    var session = new ReplaySession(runId, render);
    _active = session;

    var startValues = new Dictionary<string, StoredRunState>(StringComparer.Ordinal);
    foreach (StoredRunState state in saved.States)
      startValues[state.StateId] = state;

    ReplayProvider[] begun = ReplayProviders.All.Where(provider => provider.FollowsReplays).ToArray();
    session.Begun = begun;
    session.Failures = new int[begun.Length];
    session.Events = ReplayRunEvents.For(session, begun, startValues, saved.Events);
    foreach (ReplayProvider provider in begun)
    {
      try
      {
        provider.InvokeBegin(render != null);
      }
      catch (Exception exception)
      {
        ModApiLog.ProviderFailed(provider, ReplayProvider.BeginName, exception);
      }
      session.Events.GiveStartValue(provider);
    }
    return session;
  }

  /// <summary>
  /// Advances an in-game session's clock from real time. The mod calls this every frame; it does
  /// nothing while no in-game session runs.
  /// </summary>
  public static void TickInGame()
  {
    ReplaySession session = _active;
    if (session == null || session.Render != null || session.Ended)
      return;
    Clock(session, session.ElapsedTicks);
  }

  /// <summary>
  /// The render's actual video size and rate, once the renderer has settled them. What the
  /// renderer takes, such as overlay videos, stays as the session began.
  /// </summary>
  public static void UpdateRender(ReplayRender render)
  {
    ReplaySession session = _active;
    if (session != null && session.Render != null && render != null)
      session.Render = session.Render.WithVideo(render.Width, render.Height, render.VideoFps);
  }

  /// <summary>Sets the session clock, in 100-ns ticks from the session's start, and tells providers.</summary>
  public static void Clock(long ticks)
  {
    ReplaySession session = _active;
    if (session != null && !session.Ended)
      Clock(session, ticks);
  }

  private static void Clock(ReplaySession session, long ticks)
  {
    if (ticks < session.Ticks)
      ticks = session.Ticks;
    session.Ticks = ticks;
    ReplayProvider[] providers = session.Begun;
    for (int index = 0; index < providers.Length; index++)
    {
      ReplayProvider provider = providers[index];
      if (provider.Clock == null || !ReplayProviders.IsCurrent(provider))
        continue;
      try
      {
        provider.Clock(ticks);
      }
      catch (Exception exception)
      {
        ReportFrameFailure(session, index, ReplayProvider.ClockName, exception);
      }
    }
  }

  /// <summary>
  /// Hands providers the events added up to <paramref name="replayTimeUs"/> on the run's
  /// timeline. In the game: a late event gets its time measured back from <paramref name="nowTicks"/>.
  /// </summary>
  public static void AdvanceEvents(long replayTimeUs, long nowTicks)
  {
    ReplaySession session = _active;
    if (session != null && !session.Ended)
      session.Events?.AdvanceTo(replayTimeUs, nowTicks);
  }

  /// <summary>
  /// Hands providers the events added up to <paramref name="replayTimeUs"/>, each at the
  /// session time <paramref name="ticksAt"/> gives for its replay time. Renders only.
  /// </summary>
  public static void AdvanceEvents(long replayTimeUs, Func<long, long> ticksAt)
  {
    ReplaySession session = _active;
    if (session != null && !session.Ended)
      session.Events?.AdvanceTo(replayTimeUs, ticksAt);
  }

  /// <summary>
  /// A timeline seek to <paramref name="replayTimeUs"/>: each provider starts over from the run's
  /// start value and gets its events up to there again, all at <paramref name="nowTicks"/>.
  /// </summary>
  public static void SeekEvents(long replayTimeUs, long nowTicks)
  {
    ReplaySession session = _active;
    if (session != null && !session.Ended)
      session.Events?.SeekTo(replayTimeUs, nowTicks);
  }

  // Only a seek needs the counts. A mod which does not request them costs the key feed
  // no index, whether it follows the individual key edges or not.
  internal static bool WantsKeyHistory
  {
    get
    {
      ReplaySession session = _active;
      if (session == null || session.Ended || session.Render != null)
        return false;
      foreach (ReplayProvider provider in session.Begun)
        if ((provider.KeyCount != null || provider.KeyState != null) && ReplayProviders.IsCurrent(provider))
          return true;
      return false;
    }
  }

  internal static void KeyCount(KeyCode key, int? nativeKey, int presses, long ticks)
  {
    ReplaySession session = _active;
    if (session == null || session.Ended || session.Render != null)
      return;
    for (int index = 0; index < session.Begun.Length; index++)
    {
      ReplayProvider provider = session.Begun[index];
      if (provider.KeyCount == null || !ReplayProviders.IsCurrent(provider))
        continue;
      try
      {
        provider.KeyCount(key, nativeKey, presses, ticks);
      }
      catch (Exception exception)
      {
        ReportFrameFailure(session, index, ReplayProvider.KeyCountName, exception);
      }
    }
  }

  /// <summary>A recorded key, at <paramref name="ticks"/> on the session clock.</summary>
  public static void Key(KeyCode key, int? nativeKey, bool down, long ticks) =>
    SendKey(key, nativeKey, down, ticks, snapshot: false, seek: false);

  // A held key at the recording boundary was delivered as a down to older providers.
  // Keep that behavior. Only providers opting into key state see holds restored by a seek.
  internal static void KeyState(KeyCode key, int? nativeKey, bool down, long ticks, bool seek) =>
    SendKey(key, nativeKey, down, ticks, snapshot: true, seek);

  private static void SendKey(KeyCode key, int? nativeKey, bool down, long ticks, bool snapshot, bool seek)
  {
    ReplaySession session = _active;
    if (session == null || session.Ended)
      return;
    ReplayProvider[] providers = session.Begun;
    for (int index = 0; index < providers.Length; index++)
    {
      ReplayProvider provider = providers[index];
      bool asState = snapshot && provider.KeyState != null;
      var callback =
        asState ? provider.KeyState
        : seek ? null
        : provider.Key;
      if (callback == null || !ReplayProviders.IsCurrent(provider))
        continue;
      try
      {
        callback(key, nativeKey, down, ticks);
      }
      catch (Exception exception)
      {
        ReportFrameFailure(session, index, asState ? ReplayProvider.KeyStateName : ReplayProvider.KeyName, exception);
      }
    }
  }

  /// <summary>Adds the canvases providers want in the video to <paramref name="into"/>. Renders only.</summary>
  public static void CollectCanvases(List<Canvas> into)
  {
    ReplaySession session = _active;
    if (session == null || session.Ended || session.Render == null)
      return;
    ReplayProvider[] providers = session.Begun;
    for (int index = 0; index < providers.Length; index++)
    {
      ReplayProvider provider = providers[index];
      if (!provider.ProvidesCanvases || !ReplayProviders.IsCurrent(provider))
        continue;
      try
      {
        if (provider.SingleCanvas != null)
        {
          Canvas canvas = provider.SingleCanvas();
          if (canvas != null)
            into.Add(canvas);
          continue;
        }
        IEnumerable<Canvas> canvases = provider.Canvases();
        if (canvases == null)
          continue;
        foreach (Canvas canvas in canvases)
          if (canvas != null)
            into.Add(canvas);
      }
      catch (Exception exception)
      {
        ReportFrameFailure(session, index, ReplayProvider.CanvasesName, exception);
      }
    }
  }

  /// <summary>Just before a render captures a frame.</summary>
  public static void BeforeCapture() => Capture(before: true);

  /// <summary>Just after a render captured a frame.</summary>
  public static void AfterCapture() => Capture(before: false);

  private static void Capture(bool before)
  {
    ReplaySession session = _active;
    if (session == null || session.Ended || session.Render == null)
      return;
    ReplayProvider[] providers = session.Begun;
    for (int index = 0; index < providers.Length; index++)
    {
      ReplayProvider provider = providers[index];
      Action hook = before ? provider.BeforeCapture : provider.AfterCapture;
      if (hook == null || !ReplayProviders.IsCurrent(provider))
        continue;
      try
      {
        hook();
      }
      catch (Exception exception)
      {
        ReportFrameFailure(
          session,
          index,
          before ? ReplayProvider.BeforeCaptureName : ReplayProvider.AfterCaptureName,
          exception
        );
      }
    }
  }

  /// <summary>
  /// Adds the videos providers want laid over the finished video to <paramref name="into"/>.
  /// Renders only, once after the last frame. A provider may block here until its videos are
  /// written. Entries that can't be used are left out and logged.
  /// </summary>
  public static void CollectOverlayVideos(List<ReplayOverlayVideo> into)
  {
    ReplaySession session = _active;
    if (session == null || session.Ended || session.Render == null)
      return;
    foreach (ReplayProvider provider in session.Begun)
    {
      if (provider.OverlayVideos == null || !ReplayProviders.IsCurrent(provider))
        continue;
      var collector = new OverlayVideoCollector(provider, into);
      try
      {
        provider.OverlayVideos(collector.Add);
      }
      catch (Exception exception)
      {
        ModApiLog.ProviderFailed(provider, ReplayProvider.OverlayVideosName, exception);
      }
      finally
      {
        collector.Close();
      }
    }
  }

  /// <summary>The <c>add</c> callback one provider gets. It takes videos only during the call.</summary>
  private sealed class OverlayVideoCollector
  {
    private readonly ReplayProvider _provider;
    private readonly List<ReplayOverlayVideo> _into;
    private bool _closed;

    public OverlayVideoCollector(ReplayProvider provider, List<ReplayOverlayVideo> into)
    {
      _provider = provider;
      _into = into;
    }

    public void Add(string path, RectInt source, RectInt target)
    {
      string problem = Problem(path, source, target);
      if (problem != null)
      {
        ModApiLog.Write("[ReplayApi] " + _provider.Id + ": overlay video " + path + " was left out: " + problem + ".");
        return;
      }
      _into.Add(new ReplayOverlayVideo(_provider.Id, path, source, target));
    }

    public void Close() => _closed = true;

    private string Problem(string path, RectInt source, RectInt target)
    {
      if (_closed)
        return "it was added after " + ReplayProvider.OverlayVideosName + " returned";
      if (string.IsNullOrWhiteSpace(path))
        return "the path is empty";
      if (!Path.IsPathRooted(path))
        return "the path is not absolute";
      if (!File.Exists(path))
        return "the file does not exist";
      if (source.width <= 0 || source.height <= 0)
        return "the source is " + source.width + "x" + source.height + " pixels";
      if (target.width <= 0 || target.height <= 0)
        return "the target is " + target.width + "x" + target.height + " pixels";
      return null;
    }
  }

  /// <summary>Ends <paramref name="session"/> once. Providers unregistered since it began are not called.</summary>
  public static void End(ReplaySession session)
  {
    if (session == null || session.Ended)
      return;
    session.Ended = true;
    if (_active == session)
      _active = null;
    foreach (ReplayProvider provider in session.Begun)
    {
      if (!ReplayProviders.IsCurrent(provider))
        continue;
      try
      {
        provider.InvokeEnd();
      }
      catch (Exception exception)
      {
        ModApiLog.ProviderFailed(provider, ReplayProvider.EndName, exception);
      }
    }
  }

  internal static void ReportFrameFailure(ReplaySession session, int index, string member, Exception exception)
  {
    if (++session.Failures[index] > MaxReportedFailures)
      return;
    ModApiLog.ProviderFailed(session.Begun[index], member, exception);
  }

  /// <summary>
  /// Reads a saved value into <paramref name="target"/>, or null when it can't be read.
  /// <paramref name="eventName"/> names the event type, or is null for the start value: a start
  /// value that can't be read reaches the provider as null, and an event is skipped.
  /// </summary>
  internal static object ReadOrNull(
    ReplayProvider provider,
    RunValueTarget target,
    string eventName,
    string shapeId,
    string shapeJson,
    string valueJson
  )
  {
    RunStateReadPlan plan = target.PlanFor(shapeId, shapeJson);
    if (!plan.IsReadable)
    {
      ReportUnreadable(provider, eventName, shapeId, plan.Problem);
      return null;
    }
    try
    {
      return provider.Read(plan, valueJson);
    }
    catch (ReplayProviderException exception)
    {
      ModApiLog.ProviderFailed(
        provider,
        eventName == null ? ReplayProvider.UpgradeName : ReplayProvider.EventUpgradeName,
        exception
      );
      return null;
    }
    catch (RunStateValueException exception)
    {
      ReportUnreadable(provider, eventName, shapeId, exception.Message);
      return null;
    }
  }

  private static readonly HashSet<string> Reported = new HashSet<string>(StringComparer.Ordinal);

  private static void ReportUnreadable(ReplayProvider provider, string eventName, string shapeId, string problem)
  {
    if (!Reported.Add(provider.Id + "/" + shapeId + "/" + (eventName ?? "")))
      return;
    ModApiLog.Write(
      "[ReplayApi] "
        + provider.Id
        + (
          eventName != null
            ? ": a "
              + eventName
              + " event in this run can't be read: "
              + problem
              + " "
              + ReplayProvider.EventName
              + " skips it."
            : ": this run's start value can't be read: "
              + problem
              + " "
              + ReplayProvider.StateName
              + " gets null instead."
        )
    );
  }

  /// <summary>Reports once that a run holds events of a type no <c>OnReplayEvent</c> overload takes.</summary>
  internal static void ReportMissingEventHandler(ReplayProvider provider, string savedName)
  {
    if (!Reported.Add(provider.Id + "/missing/" + savedName))
      return;
    string name = RunStateTypeNames.Short(savedName);
    ModApiLog.Write(
      "[ReplayApi] "
        + provider.Id
        + ": this run has "
        + name
        + " events, but "
        + provider.ProviderTypeName
        + " has no "
        + ReplayProvider.EventName
        + "("
        + name
        + " e, long ticks), so they are skipped."
    );
  }

  internal static void ResetForTests()
  {
    _active = null;
    Reported.Clear();
  }
}

/// <summary>The video a render session draws into, and what its renderer takes.</summary>
internal sealed class ReplayRender
{
  public readonly int Width;
  public readonly int Height;
  public readonly int VideoFps;

  /// <summary>The renderer lays providers' videos over the finished video.</summary>
  public readonly bool TakesOverlayVideos;

  /// <summary>The FFmpeg executable TUFReplay shares with the renderer, or null.</summary>
  public readonly string FfmpegPath;

  public ReplayRender(int width, int height, int videoFps, bool takesOverlayVideos = false, string ffmpegPath = null)
  {
    Width = width;
    Height = height;
    VideoFps = videoFps;
    TakesOverlayVideos = takesOverlayVideos;
    FfmpegPath = ffmpegPath;
  }

  /// <summary>The same renderer, drawing a video of this size and rate.</summary>
  public ReplayRender WithVideo(int width, int height, int videoFps) =>
    new ReplayRender(width, height, videoFps, TakesOverlayVideos, FfmpegPath);
}

/// <summary>A provider's video to lay over the finished video. Pixels from the top left.</summary>
internal readonly struct ReplayOverlayVideo
{
  public readonly string ProviderId;
  public readonly string Path;

  /// <summary>The part of each of the video's frames to use.</summary>
  public readonly RectInt Source;

  /// <summary>Where that part goes in the rendered video.</summary>
  public readonly RectInt Target;

  public ReplayOverlayVideo(string providerId, string path, RectInt source, RectInt target)
  {
    ProviderId = providerId;
    Path = path;
    Source = source;
    Target = target;
  }
}

internal sealed class ReplaySession
{
  public readonly string RunId;

  /// <summary>The video being rendered, or null for a replay played in the game.</summary>
  public ReplayRender Render { get; internal set; }

  private readonly long _startTimestamp = Stopwatch.GetTimestamp();
  private long _ticks;

  internal ReplayProvider[] Begun = Array.Empty<ReplayProvider>();
  internal int[] Failures = Array.Empty<int>();

  /// <summary>The start values and events providers saved with the run, handed back at their times.</summary>
  internal ReplayRunEvents Events;
  internal bool Ended;

  public ReplaySession(string runId, ReplayRender render)
  {
    RunId = runId;
    Render = render;
  }

  /// <summary>The session clock in 100-ns ticks. Read from any thread.</summary>
  public long Ticks
  {
    get => Interlocked.Read(ref _ticks);
    internal set => Interlocked.Exchange(ref _ticks, value);
  }

  /// <summary>Real time since the session began, in 100-ns ticks.</summary>
  internal long ElapsedTicks
  {
    get
    {
      long elapsed = Stopwatch.GetTimestamp() - _startTimestamp;
      return (long)(elapsed * (10_000_000.0 / Stopwatch.Frequency));
    }
  }

  public void End() => ReplaySessions.End(this);
}
