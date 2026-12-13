using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace TUFReplay.Replay.Seeking;

// A seek that restarts ADOFAI resets the level first and reaches the target a few frames later, so
// the level's opening would flash on screen in between. The curtain holds the last frame before the
// reset over the game until the restart lands. The frame is read after it has been drawn, so the
// restart runs at the end of that frame instead of at once.
internal sealed class ReplaySeekCurtain : MonoBehaviour
{
  // Under the timeline (32000) and the camera overlay (31999), which keep drawing live on top.
  private const int SortOrder = 31998;
  private const float TimeoutSeconds = 5f;

  private static ReplaySeekCurtain _instance;

  private RawImage _image;
  private Texture2D _frame;
  private float _hideAt;

  // Runs the restart after the current frame is captured and shown. Falls back to running it now.
  internal static void CoverThen(Action restart) => Cover(restart, TimeoutSeconds);

  // Same, but the still stays up until Hide, for a replay that prepares before it starts.
  internal static void HoldThen(Action action) => Cover(action, float.PositiveInfinity);

  private static void Cover(Action action, float timeoutSeconds)
  {
    ReplaySeekCurtain curtain = Instance();
    if (curtain == null)
    {
      action();
      return;
    }
    curtain.StartCoroutine(curtain.CaptureThen(action, timeoutSeconds));
  }

  internal static void Hide()
  {
    if (_instance != null)
      _instance.Clear();
  }

  private static ReplaySeekCurtain Instance()
  {
    if (_instance != null)
      return _instance;
    try
    {
      var root = new GameObject("TUFReplaySeekCurtain", typeof(RectTransform), typeof(Canvas));
      DontDestroyOnLoad(root);
      Canvas canvas = root.GetComponent<Canvas>();
      canvas.renderMode = RenderMode.ScreenSpaceOverlay;
      canvas.overrideSorting = true;
      canvas.sortingOrder = SortOrder;

      var imageObject = new GameObject("Frame", typeof(RectTransform), typeof(RawImage));
      imageObject.transform.SetParent(root.transform, false);
      var rect = (RectTransform)imageObject.transform;
      rect.anchorMin = Vector2.zero;
      rect.anchorMax = Vector2.one;
      rect.offsetMin = Vector2.zero;
      rect.offsetMax = Vector2.zero;

      _instance = root.AddComponent<ReplaySeekCurtain>();
      _instance._image = imageObject.GetComponent<RawImage>();
      _instance._image.raycastTarget = false;
      _instance._image.enabled = false;
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplaySeekCurtain", exception);
      _instance = null;
    }
    return _instance;
  }

  private IEnumerator CaptureThen(Action restart, float timeoutSeconds)
  {
    yield return new WaitForEndOfFrame();
    try
    {
      Clear();
      // Translucent UI leaves alpha below 1 in the frame buffer, so a full screenshot would let the
      // scene behind show through wherever the editor UI was. Reading only RGB makes the still opaque.
      _frame = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, mipChain: false);
      _frame.ReadPixels(new Rect(0f, 0f, Screen.width, Screen.height), 0, 0, recalculateMipMaps: false);
      _frame.Apply(updateMipmaps: false, makeNoLongerReadable: true);
      _image.texture = _frame;
      _image.enabled = true;
      _hideAt = Time.unscaledTime + timeoutSeconds;
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplaySeekCurtain.Capture", exception);
      Clear();
    }
    restart();
  }

  private void Update()
  {
    if (_frame != null && Time.unscaledTime >= _hideAt)
      Clear();
  }

  private void Clear()
  {
    if (_image != null)
    {
      _image.enabled = false;
      _image.texture = null;
    }
    if (_frame != null)
    {
      Destroy(_frame);
      _frame = null;
    }
  }

  private void OnDestroy()
  {
    Clear();
    if (_instance == this)
      _instance = null;
  }
}
