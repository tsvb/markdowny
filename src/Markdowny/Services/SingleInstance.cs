using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.Win32.SafeHandles;

namespace Markdowny.Services;

/// <summary>
/// One markdowny per user and Windows session. Files opened while it runs (from File Explorer,
/// which starts one markdowny per selected file, or from the command line) open as tabs in its
/// window, so two windows never write the same settings or auto-save the same file.
/// </summary>
/// <remarks>
/// The first markdowny takes a named mutex and listens on a named pipe. A later one sends its file
/// paths (made absolute in its own folder) over the pipe, lets the first one come to the front, and
/// exits once it hears back. Requests that arrive before the first window is ready wait for it.
/// Only processes of the same user can connect, and they could start markdowny with those files anyway.
/// </remarks>
public sealed class SingleInstance
{
    /// <summary>Set by the self-test for the markdowny processes it starts: they only send, and never open a window.</summary>
    public const string TestNameVariable = "MARKDOWNY_SELFTEST_INSTANCE";

    private const byte Accepted = 1;
    private const byte Refused = 0;
    private const int MaxPaths = 10_000;
    private const int MaxPathBytes = 64 * 1024;

    /// <summary>How long a later markdowny tries to reach a first one that doesn't answer before it opens its own window.</summary>
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(10);

    /// <summary>How long it waits, at most, while the first one is closing (a save prompt may be open).</summary>
    private static readonly TimeSpan ClosingLimit = TimeSpan.FromMinutes(2);

    /// <summary>How long a connected first markdowny may take to answer: it may still be starting.</summary>
    private static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(30);

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<DispatcherQueue> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile Func<IReadOnlyList<string>, bool>? _open;
    private volatile bool _stopped;

    private SingleInstance(Mutex mutex, string name)
    {
        _mutex = mutex;
        _pipeName = PipeName(name);
    }

    /// <summary>This process's instance, when it is the first markdowny.</summary>
    public static SingleInstance? Primary { get; private set; }

    /// <summary>The name for the current user; the pipe adds the session.</summary>
    public static string DefaultName => $"markdowny-{WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName}";

    public enum Outcome
    {
        /// <summary>This is the first markdowny: it opens the window (see <see cref="Primary"/>).</summary>
        Primary,
        /// <summary>The running markdowny took the files: exit.</summary>
        Forwarded,
        /// <summary>The running markdowny couldn't be reached: open a window of its own anyway.</summary>
        Standalone,
    }

    /// <summary>
    /// Decides, before anything else starts, whether this process opens the window or hands its
    /// files to the markdowny already running. Never throws: if anything fails, the process starts
    /// as before, with a window of its own.
    /// </summary>
    public static Outcome Claim(string name, IReadOnlyList<string> arguments)
    {
        try
        {
            var paths = arguments.Select(MakeAbsolute).ToList();
            var silence = Stopwatch.StartNew();
            var closing = Stopwatch.StartNew();
            while (true)
            {
                if (TryClaim(name) is { } primary)
                {
                    Primary = primary;
                    return Outcome.Primary;
                }
                switch (ForwardAsync(PipeName(name), paths).GetAwaiter().GetResult())
                {
                    case Answer.Accepted:
                        return Outcome.Forwarded;
                    case Answer.Refused:
                        // It is closing: it lets go of the mutex soon, or the close is canceled. Silence
                        // until then doesn't count.
                        silence.Restart();
                        if (closing.Elapsed > ClosingLimit) return Outcome.Standalone;
                        break;
                    default:
                        if (silence.Elapsed > SilenceLimit) return Outcome.Standalone;
                        break;
                }
                Thread.Sleep(100);
            }
        }
        catch (Exception ex)
        {
            // Another user's or an elevated markdowny's mutex may be out of reach, for example.
            ErrorLog.Write(ex);
            return Outcome.Standalone;
        }
    }

    /// <summary>
    /// Becomes the first markdowny for <paramref name="name"/> and starts listening, if no other
    /// process is. Call on the UI thread (or the thread that becomes it): the mutex belongs to it.
    /// </summary>
    internal static SingleInstance? TryClaim(string name)
    {
        var mutex = new Mutex(false, $@"Local\{name}");
        bool owned;
        try
        {
            owned = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            owned = true; // The last first markdowny ended without letting go: it's ours now.
        }
        if (!owned)
        {
            mutex.Dispose();
            return null;
        }
        var instance = new SingleInstance(mutex, name);
        _ = Task.Run(instance.ListenAsync);
        return instance;
    }

    /// <summary>
    /// The window is ready: files sent from now on, and those waiting, are passed to
    /// <paramref name="open"/> on the UI thread. It returns false to refuse them (the window is closing).
    /// </summary>
    public void Accept(DispatcherQueue dispatcher, Func<IReadOnlyList<string>, bool> open)
    {
        _open = open;
        _ready.TrySetResult(dispatcher);
    }

    /// <summary>
    /// Stops listening and lets go of the mutex, so the next markdowny started opens its own window.
    /// Call on the thread that claimed it, once settings are saved: the next one reads them.
    /// </summary>
    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        _stop.Cancel();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not this thread's: it is let go when the process ends.
        }
        _mutex.Dispose();
        if (Primary == this) Primary = null;
    }

    private static string PipeName(string name)
    {
        using var process = Process.GetCurrentProcess();
        return $"{name}-{process.SessionId}";
    }

    private static string MakeAbsolute(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path; // The window says why it can't be opened.
        }
    }

    // ---------- Sending ----------

    private enum Answer { Accepted, Refused, None }

    private static async Task<Answer> ForwardAsync(string pipeName, IReadOnlyList<string> paths)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(500);
            // Windows only lets the process the user started bring a window to the front: pass that on.
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverId)) AllowSetForegroundWindow(serverId);

            using var answerTime = new CancellationTokenSource(AnswerLimit);
            await pipe.WriteAsync(Encode(paths), answerTime.Token);
            await pipe.FlushAsync(answerTime.Token);
            var answer = new byte[1];
            if (await pipe.ReadAsync(answer, answerTime.Token) != 1) return Answer.None;
            return answer[0] == Accepted ? Answer.Accepted : Answer.Refused;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return Answer.None;
        }
    }

    /// <summary>A count, then each path as a length and UTF-8 bytes.</summary>
    private static byte[] Encode(IReadOnlyList<string> paths)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(paths.Count);
            foreach (var path in paths)
            {
                var bytes = Encoding.UTF8.GetBytes(path);
                writer.Write(bytes.Length);
                writer.Write(bytes);
            }
        }
        return buffer.ToArray();
    }

    // ---------- Listening ----------

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another process holds the name (it shouldn't, while we hold the mutex): later markdowny
                // processes then open their own windows.
                ErrorLog.Write(ex);
                return;
            }
            try
            {
                await server.WaitForConnectionAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                await server.DisposeAsync();
                if (ex is OperationCanceledException) return;
                continue;
            }
            // Served while the next connection is awaited: several markdowny processes start at once.
            _ = Task.Run(() => ServeAsync(server));
        }
    }

    private async Task ServeAsync(NamedPipeServerStream server)
    {
        await using (server)
        {
            try
            {
                using var requestTime = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var paths = await ReadRequestAsync(server, requestTime.Token);
                var accepted = !_stopped && await AskAsync(paths);
                await server.WriteAsync(new[] { accepted ? Accepted : Refused });
                await server.FlushAsync();
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException or ObjectDisposedException)
            {
                // The other markdowny gave up or sent something else: it opens its own window.
            }
        }
    }

    private static async Task<List<string>> ReadRequestAsync(Stream stream, CancellationToken token)
    {
        var count = await ReadInt32Async(stream, token);
        if (count is < 0 or > MaxPaths) throw new InvalidDataException("Too many paths.");
        var paths = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var length = await ReadInt32Async(stream, token);
            if (length is < 0 or > MaxPathBytes) throw new InvalidDataException("Path too long.");
            var bytes = new byte[length];
            await stream.ReadExactlyAsync(bytes, token);
            paths.Add(Encoding.UTF8.GetString(bytes));
        }
        return paths;
    }

    private static async Task<int> ReadInt32Async(Stream stream, CancellationToken token)
    {
        var bytes = new byte[4];
        await stream.ReadExactlyAsync(bytes, token);
        return BitConverter.ToInt32(bytes);
    }

    /// <summary>Waits for the window, then asks it on the UI thread to open the files.</summary>
    private async Task<bool> AskAsync(IReadOnlyList<string> paths)
    {
        var dispatcher = await _ready.Task.WaitAsync(_stop.Token);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = dispatcher.TryEnqueue(() =>
        {
            try
            {
                answer.TrySetResult(!_stopped && _open is { } open && open(paths));
            }
            catch (Exception ex)
            {
                ErrorLog.Write(ex);
                answer.TrySetResult(false);
            }
        });
        // If the window closes first, Stop ends the wait, and the answer is no.
        return queued && await answer.Task.WaitAsync(_stop.Token);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
