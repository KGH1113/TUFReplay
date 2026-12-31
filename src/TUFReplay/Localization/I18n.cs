using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace TUFReplay;

internal static class I18n
{
  private static readonly Dictionary<string, string> English = Load("en");
  private static readonly Dictionary<string, string> Korean = Load("ko");

  internal static bool IsKorean => RDString.language == SystemLanguage.Korean;

  internal static string Get(string key) => Get(key, IsKorean);

  internal static string Get(string key, bool korean)
  {
    if (korean && Korean.TryGetValue(key, out string translated) && !string.IsNullOrWhiteSpace(translated))
      return translated;
    return English.TryGetValue(key, out string original) ? original : key;
  }

  internal static string Format(string key, object first, object second) =>
    string.Format(CultureInfo.InvariantCulture, Get(key), first, second);

  private static Dictionary<string, string> Load(string language)
  {
    using var stream = typeof(I18n).Assembly.GetManifestResourceStream(
      $"TUFReplay.Localization.Strings.{language}.json"
    );
    using var reader = new StreamReader(stream);
    return JsonConvert.DeserializeObject<Dictionary<string, string>>(reader.ReadToEnd());
  }
}
