using TUFReplay.Shared.NativeInput;

namespace TUFReplay.Recording.Input;

internal interface ILinuxEvdevKeySink
{
  void OnKey(int code, bool down, long timestampNs);

  void OnRepeat();

  void OnUnmapped();

  void OnDropped();
}

// Decodes one device's input_event stream. SYN_DROPPED means the kernel buffer overflowed and
// events were lost: ignore everything up to the next SYN_REPORT, as evdev requires, and report
// the loss so the tracker resynchronizes from the key state.
internal sealed class LinuxEvdevKeyDecoder
{
  private bool _dropping;

  public void Decode(byte[] buffer, int length, ILinuxEvdevKeySink sink)
  {
    for (int offset = 0; offset + LinuxEvdev.EventSize <= length; offset += LinuxEvdev.EventSize)
    {
      LinuxEvdev.ReadEvent(buffer, offset, out long timestampNs, out ushort type, out ushort code, out int value);
      if (type == LinuxEvdev.TypeSync)
      {
        if (code == LinuxEvdev.SyncDropped)
        {
          _dropping = true;
          sink.OnDropped();
        }
        else if (code == LinuxEvdev.SyncReport)
          _dropping = false;
        continue;
      }
      if (_dropping || type != LinuxEvdev.TypeKey)
        continue;
      if (!LinuxNativeInputKey.IsRecorded(code))
      {
        sink.OnUnmapped();
        continue;
      }
      if (value == LinuxEvdev.KeyRepeated)
      {
        sink.OnRepeat();
        continue;
      }
      if (value == LinuxEvdev.KeyPressed || value == LinuxEvdev.KeyReleased)
        sink.OnKey(code, value == LinuxEvdev.KeyPressed, timestampNs);
    }
  }
}
