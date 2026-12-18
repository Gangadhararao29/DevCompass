using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using DevCompass.App.Host;

namespace DevCompass.App.Features.Runs;

public sealed record RunOutputLine(long Sequence, DateTimeOffset TimestampUtc, string Stream, string Text);

public sealed record RunSummary(
    string Id,
    string Label,
    string ApplicationId,
    string ApplicationName,
    string RepositoryId,
    string RepositoryName,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string Status,
    int? ExitCode,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? EndedAtUtc,
    int LineCount);

public sealed class RunManager : IRunTracker, IDisposable
{
    public const int MaxBufferedLines = 5000;

    private readonly ConcurrentDictionary<string, ManagedRun> _runs = new(StringComparer.Ordinal);

    public int ActiveRunCount => _runs.Values.Count(r => r.IsRunning);

    public IReadOnlyList<RunSummary> ListRuns()
    {
        return _runs.Values
            .OrderByDescending(r => r.StartedAtUtc)
            .Select(r => r.ToSummary())
            .ToList();
    }

    public RunSummary? GetRun(string runId)
    {
        return _runs.TryGetValue(runId, out var run) ? run.ToSummary() : null;
    }

    public RunSummary StartRun(ResolvedRunCommand command)
    {
        var runId = Guid.NewGuid().ToString("N")[..12];
        var job = new WindowsJobObject();

        ProcessStartInfo psi;
        if (command.UsesCmdShell)
        {
            var cmdExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            psi = new ProcessStartInfo(cmdExe)
            {
                WorkingDirectory = command.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(command.Executable);
            foreach (var arg in command.Arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }
        else
        {
            psi = new ProcessStartInfo(command.Executable)
            {
                WorkingDirectory = command.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in command.Arguments)
            {
                psi.ArgumentList.Add(arg);
            }
        }

        var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true
        };

        var managed = new ManagedRun(runId, command, process, job);
        _runs[runId] = managed;

        try
        {
            managed.Start();
            return managed.ToSummary();
        }
        catch
        {
            _runs.TryRemove(runId, out _);
            managed.Dispose();
            throw;
        }
    }

    public async Task<RunSummary?> StopRunAsync(string runId, CancellationToken cancellationToken = default)
    {
        if (!_runs.TryGetValue(runId, out var run))
        {
            return null;
        }

        await run.StopAsync(cancellationToken).ConfigureAwait(false);
        return run.ToSummary();
    }

    public async Task StopAllAsync(CancellationToken cancellationToken)
    {
        var running = _runs.Values.Where(r => r.IsRunning).ToList();
        if (running.Count == 0) return;

        await Task.WhenAll(running.Select(r => r.StopAsync(cancellationToken))).ConfigureAwait(false);
    }

    public async Task<bool> StreamOutputAsync(
        string runId,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (!_runs.TryGetValue(runId, out var run))
        {
            return false;
        }

        response.Headers.ContentType = "text/event-stream; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Accel-Buffering"] = "no";

        var (snapshot, subscriber) = run.Subscribe();
        try
        {
            long lastSeq = 0;
            foreach (var line in snapshot)
            {
                await WriteSseEventAsync(response, "line", line, cancellationToken).ConfigureAwait(false);
                lastSeq = line.Sequence;
            }

            await WriteSseEventAsync(response, "status", run.ToSummary(), cancellationToken).ConfigureAwait(false);
            await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);

            if (!run.IsRunning)
            {
                return true;
            }

            await foreach (var evt in subscriber.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (evt.Line is not null)
                {
                    if (evt.Line.Sequence <= lastSeq) continue;
                    lastSeq = evt.Line.Sequence;
                    await WriteSseEventAsync(response, "line", evt.Line, cancellationToken).ConfigureAwait(false);
                }

                if (evt.Summary is not null)
                {
                    await WriteSseEventAsync(response, "status", evt.Summary, cancellationToken).ConfigureAwait(false);
                }

                await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Client disconnected.
        }
        finally
        {
            run.Unsubscribe(subscriber);
        }

        return true;
    }

    private static async Task WriteSseEventAsync(
        HttpResponse response,
        string eventName,
        object payload,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        await response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        foreach (var run in _runs.Values)
        {
            run.Dispose();
        }
        _runs.Clear();
    }

    private sealed record StreamEvent(RunOutputLine? Line, RunSummary? Summary);

    private sealed class ManagedRun : IDisposable
    {
        private readonly string _id;
        private readonly ResolvedRunCommand _command;
        private readonly Process _process;
        private readonly WindowsJobObject _job;
        private readonly object _sync = new();
        private readonly Queue<RunOutputLine> _buffer = new();
        private readonly List<Channel<StreamEvent>> _subscribers = [];

        private long _nextSequence;
        private bool _stopRequested;
        private string _status = "running";
        private int? _exitCode;
        private DateTimeOffset? _endedAtUtc;

        public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;

        public bool IsRunning
        {
            get
            {
                lock (_sync)
                {
                    return _status == "running";
                }
            }
        }

        public ManagedRun(string id, ResolvedRunCommand command, Process process, WindowsJobObject job)
        {
            _id = id;
            _command = command;
            _process = process;
            _job = job;
        }

        public void Start()
        {
            _process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null) AppendLine("stdout", e.Data);
            };
            _process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null) AppendLine("stderr", e.Data);
            };
            _process.Exited += (_, _) => HandleProcessExited();

            if (!_process.Start())
            {
                throw new InvalidOperationException($"Failed to start '{_command.Executable}'.");
            }

            try
            {
                _job.AssignProcess(_process);
            }
            catch
            {
                try { _process.Kill(entireProcessTree: true); } catch { }
                throw;
            }

            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();

            AppendLine("system", $"Started: {_command.Executable} {string.Join(' ', _command.Arguments)} (in {_command.WorkingDirectory})");
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                if (_status != "running")
                {
                    return;
                }
                _stopRequested = true;
            }

            AppendLine("system", "Stopping process tree...");
            _job.Terminate(1);

            try
            {
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                waitCts.CancelAfter(TimeSpan.FromSeconds(5));
                await _process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Best effort wait.
            }

            FinalizeState(forcedStop: true);
        }

        private void HandleProcessExited()
        {
            FinalizeState(forcedStop: false);
        }

        private void FinalizeState(bool forcedStop)
        {
            RunSummary summary;
            List<Channel<StreamEvent>> subs;

            lock (_sync)
            {
                if (_status != "running")
                {
                    return;
                }

                int? code = null;
                try
                {
                    if (_process.HasExited)
                    {
                        code = _process.ExitCode;
                    }
                }
                catch
                {
                    // Ignore exit code read failure.
                }

                _exitCode = code;
                _endedAtUtc = DateTimeOffset.UtcNow;

                if (_stopRequested || forcedStop)
                {
                    _status = "stopped";
                }
                else
                {
                    _status = code == 0 ? "stopped" : "failed";
                }

                summary = ToSummaryLocked();
                subs = [.. _subscribers];
            }

            foreach (var ch in subs)
            {
                ch.Writer.TryWrite(new StreamEvent(null, summary));
                ch.Writer.TryComplete();
            }

            _job.Dispose();
        }

        private void AppendLine(string stream, string text)
        {
            RunOutputLine line;
            List<Channel<StreamEvent>> subs;

            lock (_sync)
            {
                line = new RunOutputLine(++_nextSequence, DateTimeOffset.UtcNow, stream, text);
                _buffer.Enqueue(line);
                while (_buffer.Count > MaxBufferedLines)
                {
                    _buffer.Dequeue();
                }

                subs = [.. _subscribers];
            }

            foreach (var ch in subs)
            {
                ch.Writer.TryWrite(new StreamEvent(line, null));
            }
        }

        public (IReadOnlyList<RunOutputLine> Snapshot, Channel<StreamEvent> Subscriber) Subscribe()
        {
            var channel = Channel.CreateUnbounded<StreamEvent>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

            lock (_sync)
            {
                if (_status == "running")
                {
                    _subscribers.Add(channel);
                }
                else
                {
                    channel.Writer.TryComplete();
                }

                return (_buffer.ToList(), channel);
            }
        }

        public void Unsubscribe(Channel<StreamEvent> subscriber)
        {
            lock (_sync)
            {
                _subscribers.Remove(subscriber);
            }
        }

        public RunSummary ToSummary()
        {
            lock (_sync)
            {
                return ToSummaryLocked();
            }
        }

        private RunSummary ToSummaryLocked()
        {
            return new RunSummary(
                Id: _id,
                Label: _command.Label,
                ApplicationId: _command.ApplicationId,
                ApplicationName: _command.ApplicationName,
                RepositoryId: _command.RepositoryId,
                RepositoryName: _command.RepositoryName,
                Executable: _command.Executable,
                Arguments: _command.Arguments,
                WorkingDirectory: _command.WorkingDirectory,
                Status: _status,
                ExitCode: _exitCode,
                StartedAtUtc: StartedAtUtc,
                EndedAtUtc: _endedAtUtc,
                LineCount: _buffer.Count);
        }

        public void Dispose()
        {
            try
            {
                _job.Terminate(1);
            }
            catch
            {
                // Ignore cleanup failure.
            }

            _job.Dispose();
            _process.Dispose();
        }
    }
}
