using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using TUFReplay;

internal static class LocalizationSuite
{
  internal static void RunAll()
  {
    var english = Read("en");
    var korean = Read("ko");
    if (!english.Keys.ToHashSet().SetEquals(korean.Keys))
      throw new Exception("The English and Korean mod catalogs must contain the same keys.");

    foreach (var (key, text) in english)
    {
      if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(korean[key]))
        throw new Exception($"Empty mod translation for {key}");
      if (I18n.Get(key, false) != text || I18n.Get(key, true) != korean[key])
        throw new Exception($"Wrong language for {key}");
      if (!Placeholders(text).SequenceEqual(Placeholders(korean[key])))
        throw new Exception($"Mismatched format arguments for {key}");
    }

    if (
      string.Format(CultureInfo.InvariantCulture, korean["replay.effects"], 12, 1234) != "이펙트 기록 중 · 12 / 1,234"
    )
      throw new Exception("Replay effect counts should use invariant grouping.");
    Console.WriteLine($"PASS {english.Count} embedded mod translations and format arguments");
  }

  private static IEnumerable<string> Placeholders(string text)
  {
    var format = System.Text.CompositeFormat.Parse(text);
    if (format.MinimumArgumentCount > 2)
      throw new Exception($"Unsupported argument count in {text}");
    return Regex.Matches(text, @"(?<!\{)\{\d+[^}]*\}").Select(match => match.Value).Order();
  }

  private static Dictionary<string, string> Read(string language)
  {
    using var stream = typeof(I18n).Assembly.GetManifestResourceStream(
      $"TUFReplay.Localization.Strings.{language}.json"
    );
    using var reader = new StreamReader(stream!);
    return JObject
      .Parse(
        reader.ReadToEnd(),
        new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }
      )
      .ToObject<Dictionary<string, string>>()!;
  }
}
