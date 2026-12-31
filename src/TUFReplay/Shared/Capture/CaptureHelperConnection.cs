using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TUFReplay.Shared.Capture;

// Each capture backend owns a connection and helper instance. All commands run
// on the recording worker; permission prompts and file finalization never block Unity.
internal sealed class CaptureHelperConnection : IDisposable
{
  // Version 4 carries host times as CLOCK_UPTIME_RAW nanoseconds.
  internal const int ProtocolVersion = 4;

  internal static ProcessStartInfo CreateLaunchInfo(string app, int port, string token)
  {
    var start = new ProcessStartInfo
    {
      FileName = "/usr/bin/open",
      Arguments = "-n " + CaptureProcessArguments.Quote(app) + " --args --connect-port " + port + " --token " + token,
      UseShellExecute = false,
      RedirectStandardError = true,
      CreateNoWindow = true,
    };
    // Steam and Doorstop target the game. Apple's arm64e open cannot load their libraries.
    start.EnvironmentVariables.Remove("DYLD_INSERT_LIBRARIES");
    start.EnvironmentVariables.Remove("DYLD_LIBRARY_PATH");
    return start;
  }

  internal bool Connected => _client != null;

  private static void Launch(string app, int port, string token)
  {
    if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
    {
      using var open = Process.Start(CreateLaunchInfo(app, port, token));
      if (open == null || !open.WaitForExit(10000) || open.ExitCode != 0)
        throw new IOException("Could not launch the capture helper.");
      return;
    }
    bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
    string binary = Path.Combine(
      Main.Instance.PayloadPath,
      "Helpers",
      windows ? "windows" : "linux",
      windows ? "tuf-capture.exe" : "tuf-capture"
    );
    var start = new ProcessStartInfo(binary, "--connect-port " + port + " --token " + token)
    {
      UseShellExecute = false,
      CreateNoWindow = true,
    };
    start.EnvironmentVariables.Remove("LD_PRELOAD");
    using var child = Process.Start(start);
    if (child == null)
      throw new IOException("Could not start the capture helper.");
  }

  private TcpClient _client;
  private StreamReader _reader;
  private StreamWriter _writer;
  private volatile bool _disposed;

  public JObject Send(JObject command)
  {
    if (_disposed)
      throw new ObjectDisposedException(nameof(CaptureHelperConnection));
    JObject response = null;

    try
    {
      EnsureConnection();
      _writer.WriteLine(command.ToString(Formatting.None));
      string line = _reader.ReadLine();
      response = line == null ? null : JObject.Parse(line);
      if ((bool?)response?["ok"] != true)
        throw new IOException((string)response?["error"] ?? "The capture helper disconnected. Restart the game.");

      return response;
    }
    catch
    {
      if (response == null)
        Reset();
      throw;
    }
  }

  private void EnsureConnection()
  {
    if (_client != null)
      return;
    string app = Path.Combine(Main.Instance.PayloadPath, "Helpers", "mac", "TUFReplayMicrophoneCapture.app");

    if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && !Directory.Exists(app))
      throw new DirectoryNotFoundException("The capture helper is missing. Reinstall TUFReplay.");
    string token = Guid.NewGuid().ToString("N");
    var listener = new TcpListener(IPAddress.Loopback, 0);
    try
    {
      listener.Start(1);
      int port = ((IPEndPoint)listener.LocalEndpoint).Port;
      Launch(app, port, token);
      IAsyncResult accept = listener.BeginAcceptTcpClient(null, null);
      using (accept.AsyncWaitHandle)
      {
        if (!accept.AsyncWaitHandle.WaitOne(10000))
          throw new TimeoutException("The capture helper did not connect. Restart the game.");
        _client = listener.EndAcceptTcpClient(accept);
      }
      if (_disposed)
        throw new ObjectDisposedException(nameof(CaptureHelperConnection));
      _client.NoDelay = true;
      NetworkStream stream = _client.GetStream();
      stream.ReadTimeout = 300000;
      _reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, true);
      _writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
      string line = _reader.ReadLine();
      var handshake = line == null ? null : JObject.Parse(line);

      if ((string)handshake?["token"] != token || (int?)handshake?["protocolVersion"] != ProtocolVersion)
        throw new IOException("The capture helper is incompatible. Reinstall TUFReplay.");
    }
    finally
    {
      listener.Stop();
    }
  }

  public void Dispose()
  {
    _disposed = true;
    // Closing the socket wakes a worker that is waiting for permission or a reply.
    _client?.Close();
  }

  private void Reset()
  {
    _reader?.Dispose();
    _writer?.Dispose();
    _client?.Dispose();
    _reader = null;
    _writer = null;
    _client = null;
  }
}
