using System;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using TUFReplay.Activity.Charts;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using TUFReplay.Replay.Models;
using TUFReplay.Shared.Threading;
using DatabaseStore = TUFReplay.Shared.Database.Database;

namespace TUFReplay.Activity.Tracking;

public sealed class RecordingActivityTracker
{
  public string AppSessionId { get; private set; }
  public string LevelSessionId { get; private set; }
  public int? TufLevelId { get; private set; }
  public string LevelPath { get; private set; }
  private GameplayChartHashes _gameplayHashes;
  private int _nextRunIndex;
  private Action _ensureApp;
  private Action _ensureLevel;
  private readonly SerialBackgroundQueue _writes = new SerialBackgroundQueue(exception =>
    Main.Instance?.LogException("Recording/ActivityPersistence", exception)
  );

  public Task PendingWrites => _writes.Completion;

  public bool StartAppSession()
  {
    if (AppSessionId != null)
      return true;

    string appSessionId = Guid.NewGuid().ToString("N");
    DateTimeOffset now = DateTimeOffset.Now;
    var session = new AppSession
    {
      Id = appSessionId,
      StartedAtUtc = now.UtcDateTime.ToString("O"),
      RecorderTimeZoneId = TimeZoneInfo.Local.Id,
      RecorderUtcOffsetMinutes = (int)now.Offset.TotalMinutes,
    };
    bool saved = false;
    Action ensure = () =>
    {
      if (saved)
        return;
      AppSessionRepository.Save(session);
      saved = true;
    };
    _ensureApp = ensure;
    _writes.Enqueue(() => RetryLockedWrite(ensure));
    AppSessionId = appSessionId;
    return true;
  }

  public void StopAppSession()
  {
    CloseLevel();

    if (AppSessionId == null)
      return;

    string id = AppSessionId;
    string endedAtUtc = DateTime.UtcNow.ToString("O");
    Action ensureApp = _ensureApp;
    _writes.Enqueue(() =>
      RetryLockedWrite(() =>
      {
        ensureApp?.Invoke();
        AppSessionRepository.CloseOrDeleteIfEmpty(id, endedAtUtc);
        ActivityChanges.Notify();
      })
    );
    AppSessionId = null;
    _ensureApp = null;
  }

  public bool OpenLevel(string levelPath, int? tufLevelId, int levelTileCount, GameplayChartHashes gameplayHashes)
  {
    if (!StartAppSession())
      return false;

    if (
      LevelSessionId != null
      && LevelPathIdentity.Equals(LevelPath, levelPath)
      && GameplayChartHash.IsV5(_gameplayHashes?.V5)
      && GameplayChartHash.Equals(_gameplayHashes.V5, gameplayHashes?.V5)
    )
    {
      return true;
    }

    CloseLevel();

    string levelSessionId = Guid.NewGuid().ToString("N");
    string openedAtUtc = DateTime.UtcNow.ToString("O");
    var level = new LevelRecord
    {
      Id = Guid.NewGuid().ToString("N"),
      SourceKind = tufLevelId.HasValue ? LevelSourceKind.Tuf : LevelSourceKind.Local,
      TufLevelId = tufLevelId,
      LevelPath = levelPath,
      LevelTileCount = levelTileCount,
      GameplayHash = gameplayHashes?.V4 == null ? null : (byte[])gameplayHashes.V4.Clone(),
      GameplayHashVersion = gameplayHashes?.V4 == null ? null : GameplayChartHash.Version,
      GameplayHashV5 = gameplayHashes?.V5 == null ? null : (byte[])gameplayHashes.V5.Clone(),
      FirstSeenAtUtc = openedAtUtc,
      LastSeenAtUtc = openedAtUtc,
    };
    var levelSession = new LevelSession
    {
      Id = levelSessionId,
      AppSessionId = AppSessionId,
      OpenedAtUtc = openedAtUtc,
    };
    Action ensureApp = _ensureApp;
    bool saved = false;
    bool metadataRead = false;
    Action ensure = () =>
    {
      if (saved)
        return;
      ensureApp();
      if (!metadataRead)
      {
        bool available = AdofaiLevelMetadataReader.TryRead(levelPath, out LevelMetadataSnapshot metadata);
        level.Song = metadata?.Song;
        level.Author = metadata?.Author;
        level.Artist = metadata?.Artist;
        level.MetadataState = available ? LevelMetadataState.Captured : LevelMetadataState.Unavailable;
        metadataRead = true;
      }
      levelSession.LevelId = LevelRepository.ResolveOrCreate(level);
      LevelSessionRepository.Save(levelSession);
      saved = true;
    };
    _ensureLevel = ensure;
    _writes.Enqueue(() => RetryLockedWrite(ensure));
    LevelSessionId = levelSessionId;
    TufLevelId = tufLevelId;
    LevelPath = levelPath;
    _gameplayHashes = gameplayHashes;
    _nextRunIndex = 0;
    return true;
  }

  public void CloseLevel()
  {
    if (LevelSessionId == null)
      return;

    string id = LevelSessionId;
    string closedAtUtc = DateTime.UtcNow.ToString("O");
    Action ensureLevel = _ensureLevel;
    _writes.Enqueue(() =>
      RetryLockedWrite(() =>
      {
        ensureLevel?.Invoke();
        LevelSessionRepository.CloseOrDeleteIfEmpty(id, closedAtUtc);
        ActivityChanges.Notify();
      })
    );
    LevelSessionId = null;
    TufLevelId = null;
    LevelPath = null;
    _gameplayHashes = null;
    _ensureLevel = null;
  }

  public RunRecord CreateRunDraft(RecordedRunPayload data, int startTile, int levelTileCount)
  {
    if (AppSessionId == null || LevelSessionId == null || data == null)
      return null;

    return new RunRecord
    {
      Id = Guid.NewGuid().ToString("N"),
      AppSessionId = AppSessionId,
      LevelSessionId = LevelSessionId,
      TufLevelId = data.TufLevelId,
      RunIndex = _nextRunIndex,
      SegmentGroupIndex = 0,
      StartedAtUtc = data.StartedAtUtc,
      LevelTileCount = levelTileCount,
      StartTile = startTile,
      NoFailMode = data.NoFailMode,
      GameplayStartSongPosition = data.GameplayStartSongPosition,
      LevelPitchPercent = data.LevelPitchPercent,
      EffectivePitch = data.EffectivePitch,
      InputCount = data.Inputs.Count,
      HitContextCount = data.HitContexts.Count,
      GameplayHash = data.GameplayHash == null ? null : (byte[])data.GameplayHash.Clone(),
      GameplayHashVersion = data.GameplayHashVersion,
      GameplayHashV5 = data.GameplayHashV5 == null ? null : (byte[])data.GameplayHashV5.Clone(),
    };
  }

  public void SaveRun(RunRecord run)
  {
    if (run == null)
      return;
    _nextRunIndex = Math.Max(_nextRunIndex, run.RunIndex + 1);
    Action ensureLevel = _ensureLevel;
    _writes.Enqueue(() =>
      RetryLockedWrite(() =>
      {
        ensureLevel?.Invoke();
        RunRepository.Save(run);
        ActivityChanges.Notify(run.Id);
      })
    );
  }

  public Task<bool> SaveRun(RunRecord run, RecordedRunPayload completed, Action persisted, Action<Exception> failed) =>
    FinishRun(run, completed, null, persisted, failed);

  /// <summary>
  /// Saves a run the moment it is cleared or failed, before its clear or fail screen, so however the
  /// player leaves that screen the run is already kept. <paramref name="row"/> is a copy the writer
  /// fills; <see cref="FinishRun"/> later adds what the screen recorded. <paramref name="persisted"/>
  /// runs only when the row is written; a failed write is retried by <see cref="FinishRun"/>.
  /// </summary>
  public EndedRunWrite SaveEndedRun(RunRecord row, RecordedRunPayload ended, Action persisted)
  {
    if (row == null || ended == null)
      throw new ArgumentNullException(row == null ? nameof(row) : nameof(ended));
    _nextRunIndex = Math.Max(_nextRunIndex, row.RunIndex + 1);
    var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var write = new EndedRunWrite(result.Task);
    Action ensureLevel = _ensureLevel;
    _writes.Enqueue(() =>
    {
      try
      {
        Recording.Sessions.RecordingPayloadBuilder.Apply(row, ended);
        // A clear is saved locked, so its microphone and camera recordings, which finish
        // saving after this row, are kept instead of expiring.
        row.Locked = row.IsClear;
        RetryLockedWrite(() =>
        {
          ensureLevel?.Invoke();
          RunRepository.Save(row);
        });
        write.RowSaved = true;
      }
      catch (Exception exception)
      {
        Main.Instance?.LogException("Recording/ActivityPersistence", exception);
        Main.Instance?.Log(
          "[Recording] Saving the run as it ended failed; it is saved whole when its screen ends. runId=" + row.Id
        );
        result.TrySetResult(false);
        return;
      }
      finally
      {
        row.ReplayArtifact = null;
      }
      result.TrySetResult(true);
      persisted?.Invoke();
      ActivityChanges.Notify(row.Id);
    });
    return write;
  }

  /// <summary>
  /// Saves the run once it is over: after its clear or fail screen, or when the player leaves
  /// mid-run. With <paramref name="ended"/> written, it adds what the screen recorded to that row and
  /// keeps the row if this part fails. Otherwise it saves the whole run, and <paramref name="failed"/>
  /// runs when that fails. The task is true when the run is in the database.
  /// </summary>
  public Task<bool> FinishRun(
    RunRecord run,
    RecordedRunPayload completed,
    EndedRunWrite ended,
    Action persisted,
    Action<Exception> failed
  )
  {
    if (run == null || completed == null)
      throw new ArgumentNullException(run == null ? nameof(run) : nameof(completed));
    _nextRunIndex = Math.Max(_nextRunIndex, run.RunIndex + 1);
    var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    Action ensureLevel = _ensureLevel;
    _writes.Enqueue(() =>
    {
      // The writer is serial, so the end save has already run.
      bool rowSaved = ended?.RowSaved == true;
      bool kept = true;
      try
      {
        Recording.Sessions.RecordingPayloadBuilder.Apply(run, completed);
        if (rowSaved)
          RetryLockedWrite(() => kept = RunRepository.MergeEndedRun(run));
        else
        {
          run.Locked = run.IsClear;
          RetryLockedWrite(() =>
          {
            ensureLevel?.Invoke();
            RunRepository.Save(run);
          });
        }
      }
      catch (Exception exception)
      {
        if (!rowSaved)
        {
          result.TrySetResult(false);
          failed?.Invoke(exception);
          throw;
        }
        Main.Instance?.LogException("Recording/ActivityPersistence", exception);
        Main.Instance?.Log("[Recording] Kept the run as it ended; its screen was not added. runId=" + run.Id);
      }
      finally
      {
        // The run draft stays referenced until the next attempt; only the database
        // write needs the serialized CSVs.
        run.ReplayArtifact = null;
      }
      if (!kept)
      {
        // Deleted on the website while its screen was up: leave it deleted.
        Main.Instance?.Log("[Recording] The run was deleted before its screen ended. runId=" + run.Id);
        result.TrySetResult(false);
        ActivityChanges.Notify();
        return;
      }
      result.TrySetResult(true);
      persisted?.Invoke();
      ActivityChanges.Notify(run.Id);
    });
    return result.Task;
  }

  /// <summary>The row <see cref="SaveEndedRun"/> writes, which <see cref="FinishRun"/> completes.</summary>
  public sealed class EndedRunWrite
  {
    internal EndedRunWrite(Task<bool> saved)
    {
      Saved = saved;
    }

    /// <summary>True once the row is in the database.</summary>
    public Task<bool> Saved { get; }

    // Written and read on the serial writer only.
    internal bool RowSaved;
  }

  private static void RetryLockedWrite(Action write)
  {
    for (int attempt = 0; ; attempt++)
    {
      try
      {
        write();
        return;
      }
      catch (SqliteException exception) when (attempt < 2 && DatabaseStore.IsTransientLock(exception))
      {
        System.Threading.Thread.Sleep(50 * (attempt + 1));
      }
    }
  }
}
