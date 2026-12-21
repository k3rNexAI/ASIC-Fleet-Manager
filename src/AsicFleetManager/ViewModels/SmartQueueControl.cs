using System.Diagnostics;

namespace AsicFleetManager.ViewModels;

/// <summary>Управляет Smart-очередью только на границах пачек; уже отправленные запросы завершаются.</summary>
public sealed class SmartQueueControl : IDisposable
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource _resumed = CompletedSource();
    private bool _isPaused;

    public bool IsPaused
    {
        get { lock (_sync) return _isPaused; }
    }

    public bool IsStopped => _stop.IsCancellationRequested;

    public void Pause()
    {
        lock (_sync)
        {
            if (_isPaused || IsStopped) return;
            _isPaused = true;
            _resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (!_isPaused || IsStopped) return;
            _isPaused = false;
            _resumed.TrySetResult();
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (IsStopped) return;
            _stop.Cancel();
            _isPaused = false;
            _resumed.TrySetResult();
        }
    }

    public async Task WaitUntilResumedAsync()
    {
        while (true)
        {
            Task resumed;
            lock (_sync)
            {
                _stop.Token.ThrowIfCancellationRequested();
                if (!_isPaused) return;
                resumed = _resumed.Task;
            }
            await resumed.WaitAsync(_stop.Token);
        }
    }

    /// <summary>Таймер задержки останавливает отсчёт, пока очередь приостановлена.</summary>
    public async Task DelayWhileActiveAsync(TimeSpan delay)
    {
        var remaining = delay;
        while (remaining > TimeSpan.Zero)
        {
            await WaitUntilResumedAsync();
            var slice = remaining > TimeSpan.FromMilliseconds(250)
                ? TimeSpan.FromMilliseconds(250)
                : remaining;
            var timer = Stopwatch.StartNew();
            await Task.Delay(slice, _stop.Token);
            timer.Stop();
            if (!IsPaused) remaining -= timer.Elapsed;
        }
    }

    public void Dispose() => _stop.Dispose();

    private static TaskCompletionSource CompletedSource()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }
}
