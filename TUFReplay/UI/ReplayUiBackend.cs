using System;
using ElementUI;
using ElementUI.Ugui;
using UnityEngine;
using UnityEngine.UI;

namespace TUFReplay.UI;

// Use Unity's selectable states and ColorBlock fades for replay controls.
internal sealed class ReplayUiBackend : UguiBackend
{
  public ReplayUiBackend(UguiTheme theme)
    : base(theme) { }

  public override IButtonPeer CreateButton(IContainerPeer parent, ButtonStyle style) =>
    new ReplayButtonPeer(Parent(parent));

  private sealed class ReplayButtonPeer : ContainerPeer, IButtonPeer
  {
    private readonly Button button;
    private Action clicked;

    public ReplayButtonPeer(Transform parent)
      : base(parent, "Button")
    {
      button = GameObject.AddComponent<Button>();
      button.navigation = new Navigation { mode = Navigation.Mode.None };
      button.onClick.AddListener(() => clicked?.Invoke());
    }

    public Action Clicked
    {
      set => clicked = value;
    }

    public void SetInteractable(bool interactable) => button.interactable = interactable;

    public void SetSelected(bool selected) { }
  }
}
