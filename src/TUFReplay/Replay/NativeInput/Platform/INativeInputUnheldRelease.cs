namespace TUFReplay.Replay.NativeInput;

// Emitters whose key-ups are harmless for keys that are not down. Moving the timeline releases
// every key the recording uses through this, not only the ones the replay knows it holds, so no
// key stays down if that bookkeeping ever goes wrong.
public interface INativeInputUnheldRelease
{
  // False for keys a lone event can act on: mouse buttons (a button-up can click), lock keys and
  // input-method keys (they toggle), and modifiers (on macOS a lone Right Option up left it pressed
  // in the key viewer and inverted every press after). Those go up only while the replay holds them.
  bool CanReleaseUnheld(int key);
}
