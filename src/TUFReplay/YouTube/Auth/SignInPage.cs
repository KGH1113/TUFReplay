using System.IO;
using System.Net;
using System.Text;

namespace TUFReplay.YouTube.Auth;

/// <summary>What the browser shows after Google's page: whether the channel is linked, and what to do now.</summary>
internal static class SignInPage
{
  private const string Resource = "TUFReplay.YouTube.Auth.SignInPage.html";

  public static string Linked(string channelTitle, bool korean) =>
    Fill(
      "linked",
      korean ? "채널을 연결했어요" : "Your channel is linked",
      korean ? "TUFReplay로 돌아가세요. 이 탭은 닫아도 돼요." : "Go back to TUFReplay. You can close this tab.",
      channelTitle,
      "",
      korean
    );

  public static string Failed(string errorCode, string retryLink, bool korean) =>
    Fill(
      "failed",
      korean ? "아직 채널을 연결하지 않았어요" : "Your channel isn’t linked yet",
      Reason(errorCode, korean),
      null,
      retryLink,
      korean
    );

  private static string Reason(string errorCode, bool korean)
  {
    switch (errorCode)
    {
      case YouTubeErrors.SignInCancelled:
        return korean
          ? "Google 로그인을 취소해서 바뀐 건 없어요."
          : "Google sign-in was cancelled, so nothing changed.";
      case YouTubeErrors.PermissionMissing:
        return korean
          ? "다음 Google 화면에서 TUFReplay의 동영상 업로드 항목에 체크해 주세요."
          : "On Google’s next screen, tick the box that lets TUFReplay upload videos.";
      case YouTubeErrors.ChannelMissing:
        return korean
          ? "이 Google 계정에는 아직 YouTube 채널이 없어요. 채널을 만들고 다시 연결해 주세요."
          : "This Google account has no YouTube channel yet. Create one, then link again.";
      case YouTubeErrors.Offline:
        return korean
          ? "Google에 연결하지 못했어요. 인터넷을 확인하고 다시 해 주세요."
          : "Google couldn’t be reached. Check your internet and try again.";
      default:
        return korean ? "자세한 이유는 TUFReplay에서 볼 수 있어요." : "TUFReplay shows what went wrong.";
    }
  }

  private static string Fill(
    string outcome,
    string title,
    string message,
    string channelTitle,
    string retryLink,
    bool korean
  )
  {
    using Stream stream = typeof(SignInPage).Assembly.GetManifestResourceStream(Resource);
    using var reader = new StreamReader(stream, Encoding.UTF8);
    return reader
      .ReadToEnd()
      .Replace("{{language}}", korean ? "ko" : "en")
      .Replace("{{outcome}}", outcome)
      .Replace("{{title}}", Encode(title))
      .Replace("{{message}}", Encode(message))
      .Replace("{{channel}}", Encode(channelTitle ?? ""))
      .Replace("{{retryLink}}", Encode(retryLink))
      .Replace("{{retry}}", korean ? Encode("다시 하기") : "Try again")
      .Replace(
        "{{close}}",
        Encode(korean ? "또는 이 탭을 닫고 TUFReplay로 돌아가세요." : "Or close this tab and go back to TUFReplay.")
      );
  }

  private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
