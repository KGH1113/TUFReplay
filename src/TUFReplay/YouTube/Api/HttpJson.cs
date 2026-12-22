using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TUFReplay.Shared.Media;

namespace TUFReplay.YouTube.Api;

internal static class HttpJson
{
  private const int MaximumBytes = 1024 * 1024;

  /// <summary>The response's JSON object, or null when it holds something else.</summary>
  public static async Task<JObject> ReadObjectAsync(HttpResponseMessage response, CancellationToken cancellation)
  {
    using Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
    using var output = new MemoryStream();
    await ManagedFfmpegInstaller.CopyBoundedAsync(input, output, MaximumBytes, cancellation).ConfigureAwait(false);
    try
    {
      return JToken.Parse(Encoding.UTF8.GetString(output.ToArray())) as JObject;
    }
    catch (JsonException)
    {
      return null;
    }
  }

  /// <summary>A string field, or null when it is missing or not text.</summary>
  public static string Text(JToken body, string name) =>
    body is JObject fields && fields[name]?.Type == JTokenType.String ? (string)fields[name] : null;
}
