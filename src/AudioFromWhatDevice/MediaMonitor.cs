using System.Collections.Concurrent;

namespace AudioFromWhatDevice;

// Watches what is playing and carries out pause and play, on its own thread: the calls reach other
// processes and a phone, and must never hold up the tray.
internal sealed class MediaMonitor : IDisposable
{
    // After a command, show its result at once and keep it until the source has had time to report it.
    private const long CommandHold = 1500;
    private readonly ManualResetEvent stop = new(false);
    private readonly AutoResetEvent wake = new(false);
    private readonly ConcurrentQueue<Action> commands = new();
    private readonly WindowsMediaSessions windows = new();
    private readonly AndroidPlayback android;
    private readonly Dictionary<string, (bool Playing, long Until)> commanded = new(StringComparer.Ordinal);
    private readonly HashSet<string> pausedHere = new(StringComparer.Ordinal);
    private readonly Thread worker, phoneWorker;
    private MediaSession[] local = [];
    private MediaSnapshot latest = MediaSnapshot.Empty;
    private int disposed;

    public MediaSnapshot Latest => Volatile.Read(ref latest);

    public MediaMonitor(AppSettings settings)
    {
        android = new AndroidPlayback(settings);
        worker = new Thread(Run) { IsBackground = true, Name = "Media sessions" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        phoneWorker = new Thread(() => android.Run(stop)) { IsBackground = true, Name = "Phone playback" };
        phoneWorker.Start();
    }

    // Pause everything that plays, or resume what the last pause stopped.
    public void Toggle() => Post(() =>
    {
        var action = MediaControl.Primary(Latest);
        foreach (var target in action.Targets) Send(target, action.Pause);
    });

    public void Toggle(string key) => Post(() =>
    {
        if (Latest.Sessions.FirstOrDefault(session => session.Key == key) is { } target) Send(target, target.IsPlaying);
    });

    // Settings changed: look for the phone again now.
    public void Refresh() => android.Reset();

    private void Post(Action command)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        commands.Enqueue(command);
        wake.Set();
    }

    private void Send(MediaSession target, bool pause)
    {
        if (!(target.Key.StartsWith("adb:", StringComparison.Ordinal) ? android.Send(target, pause) : windows.Send(target, pause))) return;
        var now = Environment.TickCount64;
        commanded[target.Key] = (!pause, now + CommandHold);
        if (pause) pausedHere.Add(target.Key); else pausedHere.Remove(target.Key);
        // Ask the phone again once the app there has had time to act; the hold covers the gap.
        android.PollSoon(1200);
        Publish(now);
    }

    private void Run()
    {
        long nextWindows = 0;
        while (!stop.WaitOne(0))
        {
            while (commands.TryDequeue(out var command)) command();
            var now = Environment.TickCount64;
            // Once a second is enough, except right after a command, when its effect is awaited.
            if (now >= nextWindows || commanded.Count > 0)
            {
                local = windows.Read();
                nextWindows = now + 1000;
            }
            Publish(now);
            WaitHandle.WaitAny([stop, wake], 250);
        }
    }

    private void Publish(long now)
    {
        foreach (var key in commanded.Where(entry => now >= entry.Value.Until).Select(entry => entry.Key).ToArray())
            commanded.Remove(key);
        var sessions = android.Sessions.Concat(local).Select(session =>
            commanded.TryGetValue(session.Key, out var command) ? session with { IsPlaying = command.Playing } : session).ToArray();
        // Forget a pause once its session plays again or is gone: resume must not revive stale choices.
        pausedHere.RemoveWhere(key => !sessions.Any(session => session.Key == key && !session.IsPlaying));
        Volatile.Write(ref latest, new MediaSnapshot(MediaControl.Ordered(sessions), android.Status)
            { PausedHere = [.. pausedHere], WindowsError = windows.Error });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Set();
        // A phone that stopped answering must not freeze UI shutdown.
        if (worker.Join(2000) & phoneWorker.Join(100)) { stop.Dispose(); wake.Dispose(); }
    }
}
