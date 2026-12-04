using System;
using System.Collections.Generic;
using System.IO;
using ElementUI.Ugui;
using TMPro;
using UnityEngine.TextCore;
using UnityEngine.TextCore.LowLevel;

namespace TUFReplay.UI;

internal static class ReplayUiFont
{
  private static UguiBackend _backend;

  internal static TMP_FontAsset Asset => Backend.UguiTheme.Font;

  internal static void Apply(TMP_Text text)
  {
    text.font = Asset;
    text.fontFeatures = new List<OTL_FeatureTag> { OTL_FeatureTag.kern };
  }

  internal static UguiBackend Backend
  {
    get
    {
      if (_backend != null)
        return _backend;

      string path = Path.Combine(Main.Instance.PayloadPath, "Assets", "fonts", "MAPLESTORY_OTF_BOLD.OTF");
      TMP_FontAsset font = TMP_FontAsset.CreateFontAsset(path, 0, 72, 8, GlyphRenderMode.SDFAA, 1024, 1024);
      if (font == null)
        throw new InvalidOperationException("Could not load the replay UI font from " + path);

      font.name = "MAPLESTORY_OTF_BOLD Dynamic SDF";
      // Populate Latin kerning before TMP measures the first label or wraps English copy.
      var latin = new uint[95];
      for (uint i = 0; i < latin.Length; i++)
        latin[i] = 32 + i;
      font.TryAddCharacters(latin, includeFontFeatures: true);
      // The original dynamic atlas starts empty. Keep its kerning but let actual
      // labels determine glyph packing, so the SDF is sampled at the same UVs.
      var kerning = font.fontFeatureTable.glyphPairAdjustmentRecords.ToArray();
      font.ClearFontAssetData(true);
      font.fontFeatureTable.glyphPairAdjustmentRecords.AddRange(kerning);
      font.ReadFontAssetDefinition();
      return _backend = new ReplayUiBackend(new UguiTheme { Font = font });
    }
  }
}
