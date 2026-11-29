namespace AutoRetargetter.App.Services;

/// <summary>
/// Runs an action after a quiet period. The action is posted to the captured synchronization
/// context (the UI thread in the app; inline when there is none, e.g. in the self-test).
/// </summary>
public sealed class Debouncer
{
    private readonly int mDelayMs;
    private readonly Action mAction;
    private readonly SynchronizationContext mContext;
    private CancellationTokenSource mCts;

    public Debouncer(int delayMs, Action action)
    {
        mDelayMs = delayMs;
        mAction = action;
        mContext = SynchronizationContext.Current;
    }

    public void Trigger()
    {
        mCts?.Cancel();
        var cts = mCts = new CancellationTokenSource();
        _ = Task.Delay(mDelayMs, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled || cts.IsCancellationRequested) return;
            if (mContext != null) mContext.Post(_ => { if (!cts.IsCancellationRequested) mAction(); }, null);
            else mAction();
        }, TaskScheduler.Default);
    }

    public void Cancel() => mCts?.Cancel();
}
