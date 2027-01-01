using System;
using System.Threading;
using System.Threading.Tasks;

// One main-thread owner polls one background forecast. Cancel immediately
// detaches the result. Its token stays alive until the worker has exited.
internal sealed class ForecastJob<T>
{
    private Task<T> work;
    private CancellationTokenSource cancellation;

    internal bool Pending => work != null;
    internal bool Stopping => cancellation?.IsCancellationRequested == true;

    // Rendezvous searches share a CPU budget. Keep the slot occupied until
    // the old search exits, even when its result is no longer wanted.
    internal void RequestStop() => cancellation?.Cancel();

    internal void Start(Func<CancellationToken, T> calculate)
    {
        Cancel();
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        try { work = Task.Run(() => calculate(token), token); }
        catch
        {
            cancellation.Dispose();
            cancellation = null;
            throw;
        }
    }

    internal bool TryTake(out T result, out Exception error)
    {
        result = default;
        error = null;
        if (work == null || !work.IsCompleted) return false;

        bool discard = Stopping;
        if (discard) _ = work.Exception; // Observe faults without publishing a stopped calculation.
        else if (work.Status == TaskStatus.RanToCompletion) result = work.Result;
        else error = work.Exception?.GetBaseException() ?? new TaskCanceledException(work);
        cancellation.Dispose();
        cancellation = null;
        work = null;
        return !discard;
    }

    internal void Cancel()
    {
        if (work == null) return;
        var abandoned = work;
        var source = cancellation;
        work = null;
        cancellation = null;
        source.Cancel();
        _ = abandoned.ContinueWith(completed =>
        {
            _ = completed.Exception;
            source.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
