using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using LaLaLand.Models;

namespace LaLaLand.Services;

internal sealed class MediaWorkerClient(Action<MediaWorkerState> snapshot, Action lost, Func<PlayerSource> source) : IDisposable
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<string?>> _pending = new();
    private readonly SemaphoreSlim _write = new(1);
    private readonly CancellationTokenSource _stop = new();
    private Process? _process;
    private int _id;
    public int? ProcessId => _process is { HasExited: false } p ? p.Id : null;

    public async Task StartAsync(bool monitor)
    {
        _process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--media-worker")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            WorkingDirectory = AppContext.BaseDirectory,
        }) ?? throw new InvalidOperationException("无法启动媒体监听进程");
        _ = ReadAsync(_process);
        await SendAsync(monitor ? "monitor" : "ready");
    }
    public async Task<string?> SendAsync(string command, long positionTicks = 0, string? targetAppId = null)
    {
        int id = Interlocked.Increment(ref _id);
        var reply = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        try
        {
            await _write.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                if (_process is not { HasExited: false } process) throw new IOException("媒体监听已断开");
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new MediaWorkerRequest(id, command, source(), positionTicks, targetAppId), MediaWorker.Json)).ConfigureAwait(false);
                await process.StandardInput.FlushAsync().ConfigureAwait(false);
            }
            finally { _write.Release(); }
            return await reply.Task.WaitAsync(TimeSpan.FromSeconds(10), _stop.Token).ConfigureAwait(false);
        }
        finally { _pending.TryRemove(id, out _); }
    }
    private async Task ReadAsync(Process process)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync(_stop.Token).ConfigureAwait(false) is { } line)
            {
                var message = JsonSerializer.Deserialize<MediaWorkerMessage>(line, MediaWorker.Json);
                if (message is { Kind: "snapshot", State: not null }) snapshot(message.State);
                else if (message is { Kind: "reply" } && _pending.TryGetValue(message.Id, out var reply))
                {
                    if (message.Error is null) reply.TrySetResult(message.Result);
                    else reply.TrySetException(new InvalidOperationException(message.Error));
                }
            }
        }
        catch (Exception ex) { if (!_stop.IsCancellationRequested) Log.Error("Media worker pipe interrupted", ex); }
        finally
        {
            foreach (var reply in _pending.Values) reply.TrySetException(new IOException("媒体监听进程已退出"));
            if (!_stop.IsCancellationRequested) lost();
        }
    }
    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        if (Interlocked.Exchange(ref _process, null) is not { } process) return;
        // Closing stdin asks the child to exit.
        try { process.StandardInput.Close(); }
        catch (Exception ex) { Log.Error("Stopping media worker failed", ex); }
        // Never wait on the caller (UI thread). A foreground thread still keeps the app from exiting
        // before the child is gone.
        new Thread(() =>
        {
            try { if (!process.WaitForExit(300)) process.Kill(); }
            catch (Exception ex) { Log.Error("Stopping media worker failed", ex); }
            finally { process.Dispose(); }
        }).Start();
    }
}

// Shares one short-lived child between the commands sent while no monitor runs (panel hidden), so held-down
// hotkeys do not start a process each. It is only ever sent "ready" and commands, never "monitor".
// Thread safety: callers, reply continuations, the pipe reader and the idle timer run on different threads;
// _live, _current, _disposed and each lease's Commands are only touched while holding _gate.
internal sealed class CommandMediaWorker(Func<PlayerSource> source) : IDisposable
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(10);
    private readonly object _gate = new();
    private readonly HashSet<Lease> _live = []; // every child not yet shut down, including retired busy ones
    private Lease? _current;                    // the one that accepts new commands
    private bool _disposed;

    // Client, Start and Idle are assigned under _gate before the lease is published, then never change.
    private sealed class Lease
    {
        public MediaWorkerClient Client = null!;
        public Task Start = null!;
        public Timer Idle = null!;
        public int Commands;
    }

    public async Task<string?> SendAsync(string command, long positionTicks = 0, string? targetAppId = null)
    {
        var lease = Acquire();
        try
        {
            await lease.Start.ConfigureAwait(false);
            return await lease.Client.SendAsync(command, positionTicks, targetAppId).ConfigureAwait(false);
        }
        // Broken or hung child: replace it for the next command. Never resend this one (not idempotent).
        catch (Exception ex) when (lease.Start.IsFaulted || ex is IOException or TimeoutException)
        {
            Retire(lease);
            throw;
        }
        finally { Release(lease); }
    }

    /// <summary>Stops reusing the current child; it is shut down as soon as its commands have finished.</summary>
    public void Close()
    {
        Lease? lease;
        lock (_gate) lease = _current;
        if (lease is not null) Retire(lease);
    }

    /// <summary>Application shutdown: stops every child at once, busy or not.</summary>
    public void Dispose()
    {
        Lease[] leases;
        lock (_gate)
        {
            _disposed = true;
            _current = null;
            leases = [.. _live];
            _live.Clear();
        }
        foreach (var lease in leases) Shut(lease);
    }

    private Lease Acquire()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // It may have exited while idle, before the pipe reader reported it.
            if (_current is { Start.IsCompleted: true, Client.ProcessId: null } dead) Retire(dead);
            if (_current is { } current)
            {
                current.Commands++;
                current.Idle.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                return current;
            }
            var lease = new Lease { Commands = 1 };
            lease.Client = new MediaWorkerClient(_ => { }, () => Retire(lease), source);
            lease.Idle = new Timer(_ => CloseIfIdle(lease), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _live.Add(lease);
            _current = lease;
            // Concurrent commands await this same start. A failure is captured in the task.
            lease.Start = lease.Client.StartAsync(monitor: false);
            return lease;
        }
    }

    private void Release(Lease lease)
    {
        lock (_gate)
        {
            if (--lease.Commands > 0 || !_live.Contains(lease)) return;
            if (_current == lease)
            {
                lease.Idle.Change(IdleTimeout, Timeout.InfiniteTimeSpan);
                return;
            }
            _live.Remove(lease);
        }
        Shut(lease);
    }

    private void Retire(Lease lease)
    {
        lock (_gate)
        {
            if (_current == lease) _current = null;
            if (lease.Commands > 0 || !_live.Remove(lease)) return;
        }
        Shut(lease);
    }

    private void CloseIfIdle(Lease lease)
    {
        lock (_gate)
        {
            if (_current != lease || lease.Commands > 0 || !_live.Remove(lease)) return;
            _current = null;
        }
        Shut(lease);
    }

    private static void Shut(Lease lease)
    {
        lease.Idle.Dispose();
        lease.Client.Dispose();
    }
}
