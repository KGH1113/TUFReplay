using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TUFReplay.Microphone.Capture;
using TUFReplay.Microphone.Models;
using TUFReplay.Shared.Capture;

namespace TUFReplay.Microphone.Capture;

public sealed class HelperMicrophoneCaptureBackend : IMicrophoneCaptureBackend
{
  private readonly CaptureHelperConnection _helper = new CaptureHelperConnection();
  private readonly object _stateGate = new object();
  private readonly List<MicrophoneDeviceInfo> _cachedDevices = new List<MicrophoneDeviceInfo>();
  private readonly BlockingCollection<Action> _commands = new BlockingCollection<Action>();
  private readonly Thread _commandWorker;
  private ArmState _armState;
  private string _armError;
  private int _armGeneration;
  private MicrophonePermissionState _permissionState = MicrophonePermissionState.Unknown;
  private string _permissionError;
  private bool _permissionRequested;
  private bool _permissionRefreshQueued;
  private volatile PendingRun _run;
  private bool _deviceRefreshQueued;
  private volatile bool _disposed;

  public HelperMicrophoneCaptureBackend()
  {
    _commandWorker = new Thread(ProcessCommands) { IsBackground = true, Name = "TUFReplay microphone helper" };
    _commandWorker.Start();
    _deviceRefreshQueued = true;
    QueueCommand(RefreshDevices);
  }

  public void RequestPermission()
  {
    lock (_stateGate)
    {
      if (_permissionRequested || _disposed)
        return;
      _permissionRequested = true;
      _permissionState = MicrophonePermissionState.Requesting;
      _permissionError = null;
    }

    if (!QueueCommand(CompletePermissionRequest))
      SetPermissionFailure("microphone helper is shutting down.");
  }

  public void RefreshPermissionStatus()
  {
    lock (_stateGate)
    {
      if (
        _disposed
        || _permissionRefreshQueued
        || _permissionState == MicrophonePermissionState.Requesting
        || _permissionState == MicrophonePermissionState.Checking
      )
        return;
      _permissionRefreshQueued = true;
      _permissionState = MicrophonePermissionState.Checking;
      _permissionError = null;
    }

    if (!QueueCommand(CompletePermissionRefresh))
    {
      lock (_stateGate)
        _permissionRefreshQueued = false;
      SetPermissionFailure("microphone helper is shutting down.");
    }
  }

  public MicrophonePermissionStatus GetPermissionStatus()
  {
    lock (_stateGate)
    {
      return new MicrophonePermissionStatus { State = _permissionState, Error = _permissionError };
    }
  }

  public List<MicrophoneDeviceInfo> ListDevices()
  {
    lock (_stateGate)
    {
      if (!_deviceRefreshQueued && !_disposed)
      {
        _deviceRefreshQueued = true;
        QueueCommand(RefreshDevices);
      }
      return new List<MicrophoneDeviceInfo>(_cachedDevices);
    }
  }

  public bool Arm(string deviceId, out string error)
  {
    int generation;
    lock (_stateGate)
    {
      generation = ++_armGeneration;
      _armState = ArmState.Arming;
      _armError = null;
    }
    if (!QueueCommand(() => CompleteArm(deviceId, generation)))
    {
      lock (_stateGate)
      {
        _armState = ArmState.Failed;
        _armError = "microphone helper is shutting down.";
      }
      error = _armError;
      return false;
    }
    error = null;
    return true;
  }

  public MicrophoneArmStatus GetArmStatus()
  {
    lock (_stateGate)
    {
      return new MicrophoneArmStatus
      {
        State =
          _armState == ArmState.Arming ? MicrophoneArmState.Arming
          : _armState == ArmState.Armed ? MicrophoneArmState.Armed
          : _armState == ArmState.Failed ? MicrophoneArmState.Failed
          : MicrophoneArmState.Idle,
        Error = _armError,
      };
    }
  }

  public event Action<string> RunCaptureFailed;

  // Called on the game thread at countdown. The helper aligns audio to the first
  // written sample's host time, so the begin command travels on the helper worker,
  // ahead of the run's queued end, instead of blocking ADOFAI on socket I/O.
  public bool BeginRun(string runId, string tempPath, out string error)
  {
    var run = new PendingRun(runId, tempPath);
    try
    {
      run.Clock = CaptureHostClock.CaptureSystemClock();
    }
    catch (Exception exception)
    {
      error = exception.Message;
      return false;
    }

    lock (_stateGate)
    {
      // The worker serializes arm, begin and end. Queue a fast countdown behind
      // an in-flight arm rather than dropping the whole attempt.
      if (_armState != ArmState.Armed && _armState != ArmState.Arming)
      {
        error = _armError ?? "Microphone is not armed.";
        return false;
      }
      _run = run;
    }

    if (!QueueCommand(() => CompleteBegin(run)))
    {
      lock (_stateGate)
      {
        if (ReferenceEquals(_run, run))
          _run = null;
      }
      error = "microphone helper is shutting down.";
      return false;
    }
    error = null;
    return true;
  }

  private void CompleteBegin(PendingRun run)
  {
    try
    {
      Send(
        new JObject
        {
          ["command"] = "begin",
          ["runId"] = run.RunId,
          ["path"] = run.TempPath,
        }
      );
      _connected = true;
      run.BeginSucceeded = true;
    }
    catch (Exception exception)
    {
      Main.Instance?.Log("[Microphone] capture helper failed to begin capture. error=" + exception.Message);
      RunCaptureFailed?.Invoke(exception.Message);
    }
  }

  public Task<CapturedMicrophoneRecording> EndRunAsync()
  {
    PendingRun run;
    lock (_stateGate)
    {
      run = _run;
      _run = null;
    }
    if (run == null)
      return Task.FromResult<CapturedMicrophoneRecording>(null);

    var completion = new TaskCompletionSource<CapturedMicrophoneRecording>(
      TaskCreationOptions.RunContinuationsAsynchronously
    );
    if (
      !QueueCommand(() =>
      {
        try
        {
          if (!run.BeginSucceeded)
          {
            DeleteTemp(run.TempPath);
            completion.TrySetResult(null);
            return;
          }
          JObject response = Send(new JObject { ["command"] = "end" });
          if ((long?)response["frameCount"] <= 0)
          {
            DeleteTemp(run.TempPath);
            completion.TrySetResult(null);
            return;
          }
          ulong firstSampleHostNs = (ulong?)response["firstSampleHostTimeNs"] ?? 0;
          if (firstSampleHostNs == 0)
            throw new IOException("microphone helper did not return the first sample timestamp.");
          completion.TrySetResult(
            new CapturedMicrophoneRecording
            {
              RunId = run.RunId,
              TempPath = run.TempPath,
              DeviceId = (string)response["deviceId"],
              SampleRate = (int?)response["sampleRate"] ?? 48000,
              Channels = (int?)response["channels"] ?? 1,
              FrameCount = (long)response["frameCount"],
              CaptureStartTimestampTicks = run.Clock.ToStopwatchTicks(firstSampleHostNs),
            }
          );
        }
        catch (Exception exception)
        {
          Main.Instance?.Log("[Microphone] capture helper failed to finalize capture. error=" + exception.Message);
          DeleteTemp(run.TempPath);
          completion.TrySetResult(null);
        }
      })
    )
    {
      DeleteTemp(run.TempPath);
      completion.TrySetResult(null);
    }
    return completion.Task;
  }

  private long _nextCheck;
  private int _checking;
  private bool _connected = true;
  internal event Action<bool> ConnectionChanged;

  public void Tick()
  {
    long now = Stopwatch.GetTimestamp();
    if (_run == null || now < _nextCheck || Interlocked.Exchange(ref _checking, 1) != 0)
      return;
    _nextCheck = now + Stopwatch.Frequency / 2;
    if (!QueueCommand(CheckInput))
      Interlocked.Exchange(ref _checking, 0);
  }

  private void CheckInput()
  {
    try
    {
      lock (_stateGate)
        if (_run == null || !_run.BeginSucceeded)
          return;
      bool connected = (bool?)Send(new JObject { ["command"] = "status" })["connected"] == true;
      if (connected != _connected)
      {
        _connected = connected;
        ConnectionChanged?.Invoke(connected);
      }
    }
    finally
    {
      Interlocked.Exchange(ref _checking, 0);
    }
  }

  public void Disarm()
  {
    bool shouldDisarm;
    int generation;
    PendingRun run;
    lock (_stateGate)
    {
      generation = ++_armGeneration;
      shouldDisarm = _armState == ArmState.Armed;
      _armState = ArmState.Idle;
      _armError = null;
      run = _run;
      _run = null;
    }
    if (shouldDisarm)
      QueueDisarm(generation, run?.TempPath);
    else if (!QueueCommand(() => DeleteTemp(run?.TempPath)))
      DeleteTemp(run?.TempPath);
  }

  public void Dispose()
  {
    if (_disposed)
      return;
    _disposed = true;
    lock (_stateGate)
    {
      ++_armGeneration;
      _armState = ArmState.Idle;
      _armError = null;
      _permissionState = MicrophonePermissionState.NotApplicable;
      _permissionError = null;
      _permissionRefreshQueued = false;
    }
    try
    {
      _helper.Dispose();
    }
    catch { }
    _commands.CompleteAdding();
  }

  private void CompleteArm(string deviceId, int generation)
  {
    string error = null;
    try
    {
      Send(new JObject { ["command"] = "arm", ["deviceId"] = deviceId == null ? JValue.CreateNull() : deviceId });
    }
    catch (Exception exception)
    {
      error = exception.Message;
    }

    bool stale;
    bool shouldDisarm;
    int currentGeneration;
    lock (_stateGate)
    {
      stale = generation != _armGeneration;
      currentGeneration = _armGeneration;
      shouldDisarm = stale && _armState == ArmState.Idle;
      if (!stale)
      {
        _armError = error;
        _armState = error == null ? ArmState.Armed : ArmState.Failed;
      }
    }

    if (stale)
    {
      if (error == null && shouldDisarm)
        QueueDisarm(currentGeneration);
      return;
    }

    if (error != null)
      Main.Instance?.Log("[Microphone] Arm failed. error=" + error);
  }

  private void CompletePermissionRequest()
  {
    try
    {
      JObject response = Send(new JObject { ["command"] = "authorize" });
      ApplyPermissionStatus((string)response["authorizationStatus"]);
      if (GetPermissionStatus().State == MicrophonePermissionState.Authorized)
        RefreshDevices();
    }
    catch (Exception exception)
    {
      SetPermissionFailure(exception.Message);
    }

    MicrophonePermissionStatus status = GetPermissionStatus();
    if (status.State != MicrophonePermissionState.Authorized)
      Main.Instance?.Log(
        "[Microphone] Microphone permission request finished. state="
          + status.State
          + (string.IsNullOrEmpty(status.Error) ? string.Empty : ", error=" + status.Error)
      );
  }

  private void CompletePermissionRefresh()
  {
    try
    {
      JObject response = Send(new JObject { ["command"] = "authorizationStatus" });
      ApplyPermissionStatus((string)response["authorizationStatus"]);
    }
    catch (Exception exception)
    {
      SetPermissionFailure(exception.Message);
    }
    finally
    {
      lock (_stateGate)
        _permissionRefreshQueued = false;
    }
  }

  private void ApplyPermissionStatus(string value)
  {
    MicrophonePermissionState state = ParsePermissionState(value, out string error);
    lock (_stateGate)
    {
      if (_disposed)
        return;
      _permissionState = state;
      _permissionError = error;
    }
  }

  private void SetPermissionFailure(string error)
  {
    lock (_stateGate)
    {
      if (_disposed)
        return;
      _permissionState = MicrophonePermissionState.Failed;
      _permissionError = string.IsNullOrWhiteSpace(error) ? "Microphone permission request failed." : error;
    }
  }

  internal static MicrophonePermissionState ParsePermissionState(string value, out string error)
  {
    error = null;
    switch (value)
    {
      case "authorized":
        return MicrophonePermissionState.Authorized;
      case "denied":
        return MicrophonePermissionState.Denied;
      case "restricted":
        return MicrophonePermissionState.Restricted;
      case "notDetermined":
        error = "Microphone authorization status is still undetermined after the permission request.";
        return MicrophonePermissionState.Failed;
      default:
        error = "microphone helper returned an unknown authorization status: " + (value ?? "<missing>");
        return MicrophonePermissionState.Failed;
    }
  }

  private void QueueDisarm(int generation, string tempPath = null)
  {
    if (
      !QueueCommand(() =>
      {
        lock (_stateGate)
        {
          if (generation != _armGeneration || _armState != ArmState.Idle)
            return;
        }
        try
        {
          Send(new JObject { ["command"] = "disarm" });
        }
        catch (Exception exception)
        {
          Main.Instance?.Log("[Microphone] capture helper disarm failed. error=" + exception.Message);
        }
        finally
        {
          DeleteTemp(tempPath);
        }
      })
    )
    {
      DeleteTemp(tempPath);
    }
  }

  private bool QueueCommand(Action command)
  {
    if (_disposed || _commands.IsAddingCompleted)
      return false;
    try
    {
      _commands.Add(command);
      return true;
    }
    catch (InvalidOperationException)
    {
      return false;
    }
  }

  private void ProcessCommands()
  {
    try
    {
      foreach (Action command in _commands.GetConsumingEnumerable())
      {
        try
        {
          command();
        }
        catch (Exception exception)
        {
          Main.Instance?.Log("[Microphone] capture helper command failed. error=" + exception.Message);
        }
      }
    }
    finally
    {
      _helper.Dispose();
    }
  }

  private void RefreshDevices()
  {
    try
    {
      JObject response = Send(new JObject { ["command"] = "devices" });
      var result = new List<MicrophoneDeviceInfo>();
      foreach (JToken item in response["devices"] ?? new JArray())
      {
        result.Add(
          new MicrophoneDeviceInfo
          {
            Id = (string)item["id"],
            Name = (string)item["name"],
            MinFrequency = (int?)item["minFrequency"] ?? 48000,
            MaxFrequency = (int?)item["maxFrequency"] ?? 48000,
            Bluetooth = (bool?)item["bluetooth"] ?? false,
            IsDefault = (bool?)item["isDefault"] ?? false,
          }
        );
      }
      lock (_stateGate)
      {
        _cachedDevices.Clear();
        _cachedDevices.AddRange(result);
      }
    }
    catch (Exception exception)
    {
      Main.Instance?.Log("[Microphone] macOS device refresh failed. error=" + exception.Message);
    }
    finally
    {
      lock (_stateGate)
        _deviceRefreshQueued = false;
    }
  }

  private JObject Send(JObject command)
  {
    try
    {
      return _helper.Send(command);
    }
    catch
    {
      lock (_stateGate)
      {
        if (!_helper.Connected && _armState == ArmState.Armed)
        {
          _armState = ArmState.Failed;
          _armError = "The capture helper disconnected.";
        }
      }
      throw;
    }
  }

  private static void DeleteTemp(string path)
  {
    try
    {
      if (!string.IsNullOrEmpty(path) && File.Exists(path))
        File.Delete(path);
    }
    catch { }
  }

  private sealed class PendingRun
  {
    public readonly string RunId;
    public readonly string TempPath;
    public bool BeginSucceeded;
    public CaptureHostClock Clock;

    public PendingRun(string runId, string tempPath)
    {
      RunId = runId;
      TempPath = tempPath;
    }
  }

  private enum ArmState
  {
    Idle,
    Arming,
    Armed,
    Failed,
  }
}
