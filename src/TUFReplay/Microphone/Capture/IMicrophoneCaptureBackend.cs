using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUFReplay.Microphone.Models;

namespace TUFReplay.Microphone.Capture;

public interface IMicrophoneCaptureBackend : IDisposable
{
  // Raised from a backend worker when a run accepted by BeginRun could not start.
  event Action<string> RunCaptureFailed;

  // Raised from a backend worker when ListDevices() has a new answer.
  event Action DevicesChanged;

  void RequestPermission();
  void RefreshPermissionStatus();
  MicrophonePermissionStatus GetPermissionStatus();
  List<MicrophoneDeviceInfo> ListDevices();
  bool Arm(string deviceId, out string error);
  MicrophoneArmStatus GetArmStatus();
  bool BeginRun(string runId, string tempPath, out string error);
  Task<CapturedMicrophoneRecording> EndRunAsync();
  void Tick();
  void Disarm();
}
