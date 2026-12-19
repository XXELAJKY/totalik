using System.Threading.Channels;

namespace ViaCommander.Core.Operations;

public enum JobState { Queued, Running, Completed, CompletedWithErrors, Canceled, Failed }

public sealed class OperationJob
{
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal CancellationTokenSource Cts { get; } = new();

    public int Id { get; init; }
    public required string Title { get; init; }
    public required OperationRequest Request { get; init; }
    public JobState State { get; internal set; } = JobState.Queued;
    public OperationProgress? Progress { get; internal set; }
    public OperationResult? Result { get; internal set; }
    public Exception? Error { get; internal set; }
    public Task Completion => _done.Task;

    public bool IsFinished => State is JobState.Completed or JobState.CompletedWithErrors or JobState.Canceled or JobState.Failed;

    public void Cancel() => Cts.Cancel();
    internal void MarkDone() => _done.TrySetResult();
}

/// <summary>Fronta operácií: úlohy sa vykonávajú postupne za sebou na pozadí.</summary>
public sealed class OperationQueue : IDisposable
{
    private readonly OperationRunner _runner;
    private readonly Func<IOperationUi> _uiFactory;
    private readonly Channel<OperationJob> _channel = Channel.CreateUnbounded<OperationJob>();
    private readonly List<OperationJob> _jobs = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _worker;
    private int _nextId;

    public OperationQueue(OperationRunner runner, Func<IOperationUi> uiFactory)
    {
        _runner = runner;
        _uiFactory = uiFactory;
        _worker = Task.Run(WorkerAsync);
    }

    /// <summary>Vyvolá sa z vlákna na pozadí; UI si musí zmenu prenieť na svoje vlákno.</summary>
    public event EventHandler<OperationJob>? JobChanged;

    public IReadOnlyList<OperationJob> Jobs
    {
        get { lock (_jobs) return _jobs.ToList(); }
    }

    public OperationJob Enqueue(OperationRequest request, string title)
    {
        var job = new OperationJob { Id = Interlocked.Increment(ref _nextId), Title = title, Request = request };
        lock (_jobs) _jobs.Add(job);
        Raise(job);
        _channel.Writer.TryWrite(job);
        return job;
    }

    private void Raise(OperationJob job)
    {
        try { JobChanged?.Invoke(this, job); } catch { /* chyba v UI nesmie zastaviť frontu */ }
    }

    private async Task WorkerAsync()
    {
        var reader = _channel.Reader;
        try
        {
            while (await reader.WaitToReadAsync(_shutdown.Token).ConfigureAwait(false))
            {
                while (reader.TryRead(out var job))
                {
                    if (job.Cts.IsCancellationRequested)
                    {
                        job.State = JobState.Canceled;
                        Raise(job);
                        job.MarkDone();
                        continue;
                    }
                    job.State = JobState.Running;
                    Raise(job);
                    try
                    {
                        var syncProgress = new DirectProgress(p => { job.Progress = p; Raise(job); });
                        var result = await _runner.RunAsync(job.Request, _uiFactory(), syncProgress, job.Cts.Token).ConfigureAwait(false);
                        job.Result = result;
                        job.State = result.Canceled ? JobState.Canceled
                            : result.Failures.Count > 0 ? JobState.CompletedWithErrors : JobState.Completed;
                    }
                    catch (Exception ex)
                    {
                        job.Error = ex;
                        job.State = JobState.Failed;
                    }
                    Raise(job);
                    job.MarkDone();
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private sealed class DirectProgress : IProgress<OperationProgress>
    {
        private readonly Action<OperationProgress> _action;
        public DirectProgress(Action<OperationProgress> action) => _action = action;
        public void Report(OperationProgress value) => _action(value);
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        foreach (var j in Jobs) j.Cancel();
        _channel.Writer.TryComplete();
    }
}
