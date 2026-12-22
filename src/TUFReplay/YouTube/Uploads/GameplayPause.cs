using System;
using System.Threading;
using System.Threading.Tasks;
using TUFReplay.Shared.Threading;

namespace TUFReplay.YouTube.Uploads;

/// <summary>When an upload has to stand back.</summary>
internal interface IUploadPause
{
  bool IsPaused { get; }
  Task WaitAsync(CancellationToken cancellation);
}

/// <summary>
/// Uploads stand back while ADOFAI judges input: encrypting and sending take CPU time and make
/// garbage, and both can shift judgments (see <see cref="GameplayIdleGate"/>).
/// </summary>
internal sealed class GameplayPause : IUploadPause
{
  // Between quick retries of a level there is not enough time to be worth a new connection.
  private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);

  public bool IsPaused => GameplayIdleGate.IsJudging;

  public async Task WaitAsync(CancellationToken cancellation)
  {
    do
    {
      await IdleAsync(cancellation).ConfigureAwait(false);
      await Task.Delay(SettleTime, cancellation).ConfigureAwait(false);
    } while (IsPaused);
  }

  private static async Task IdleAsync(CancellationToken cancellation)
  {
    var idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    using (cancellation.Register(() => idle.TrySetCanceled()))
    {
      GameplayIdleGate.Run(() => idle.TrySetResult(true));
      await idle.Task.ConfigureAwait(false);
    }
  }
}
