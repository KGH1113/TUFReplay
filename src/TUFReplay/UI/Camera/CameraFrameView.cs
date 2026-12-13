using ElementUI;
using ElementUI.Ugui;
using UnityEngine;
using UnityEngine.UI;

namespace TUFReplay.UI.Camera;

// The crop area can change independently of the camera texture. Keep the same
// quad and its UVs when ElementUI resizes the view, including during a drag.
internal sealed class CameraFrameView : NativeView
{
  private readonly bool _fitCrop;
  private readonly float _hitMargin;
  private RawImage _image;
  private AspectRatioFitter _fitter;

  internal CameraFrameView(bool fitCrop, float hitMargin = 0)
  {
    _fitCrop = fitCrop;
    _hitMargin = hitMargin;
  }

  protected override void Build(RectTransform rect)
  {
    var imageRect = _fitCrop ? RectPeer.Child(rect, "Preview") : rect;
    _image = imageRect.gameObject.AddComponent<RawImage>();
    _image.raycastTarget = _hitMargin > 0;
    _image.maskable = _fitCrop;
    _image.raycastPadding = new Vector4(-_hitMargin, -_hitMargin, -_hitMargin, -_hitMargin);
    _image.enabled = false;
    if (_fitCrop)
    {
      _fitter = imageRect.gameObject.AddComponent<AspectRatioFitter>();
      _fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
      _fitter.aspectRatio = 4f / 3f;
    }
  }

  protected override Size PreferredSize(Proposal proposal) =>
    new Size(proposal.HasWidth ? proposal.Width : 0, proposal.HasHeight ? proposal.Height : 0);

  internal void Present(Texture texture, Rect uv)
  {
    if (_image.texture != texture)
      _image.texture = texture;
    if (_image.uvRect != uv)
      _image.uvRect = uv;
    bool visible = texture != null;
    if (_image.enabled != visible)
      _image.enabled = visible;
    if (_fitCrop && visible)
      _fitter.aspectRatio = (float)texture.width / texture.height * Mathf.Abs(uv.width / uv.height);
  }
}
