using TUFReplay.Microphone.Capture;

namespace TUFReplay.Microphone.Capture;

public static class MicrophoneCaptureBackendFactory
{
  public static IMicrophoneCaptureBackend Create()
  {
    return new HelperMicrophoneCaptureBackend();
  }
}
