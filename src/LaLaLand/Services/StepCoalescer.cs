namespace LaLaLand.Services;

/// <summary>
/// Merges rapidly repeated relative changes (a held volume key): one operation runs at a time and everything that
/// arrives meanwhile is applied as a single sum. Single threaded: call it from the UI thread.
/// </summary>
public sealed class StepCoalescer
{
    private float _pending;
    private bool _busy;

    /// <param name="resolve">Finds the target; increments arriving while it runs are still included.</param>
    public async Task AddAsync<T>(float delta, Func<Task<T>> resolve, Func<T, float, Task> apply)
    {
        _pending += delta;
        if (_busy)
            return;
        _busy = true;
        try
        {
            while (Math.Abs(_pending) > 0.0001f)
            {
                var target = await resolve();
                float sum = _pending;
                _pending = 0;
                await apply(target, sum);
            }
        }
        finally
        {
            _pending = 0; // only non-zero after a failure: do not replay it on the next key press
            _busy = false;
        }
    }
}
