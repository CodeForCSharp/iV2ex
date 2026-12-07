using System;
using System.Threading;
using System.Threading.Tasks;

namespace iV2EX.Util
{
    public static class AsyncHelper
    {
        public static async Task<T> RetryAsync<T>(
            Func<Task<T>> factory,
            int maxRetries,
            TimeSpan? initialDelay = null,
            CancellationToken cancellationToken = default)
        {
            var attempts = Math.Max(1, maxRetries);
            var delay = initialDelay ?? TimeSpan.FromMilliseconds(300);

            for (var i = 0; ; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    return await factory();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch when (i < attempts - 1)
                {
                    await Task.Delay(delay, cancellationToken);
                    delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 3000));
                }
            }
        }

        public static Action<T> Debounce<T>(Action<T> action, TimeSpan interval)
        {
            var lastCts = new CancellationTokenSource();
            var scheduler = TaskScheduler.FromCurrentSynchronizationContext();
            return arg =>
            {
                lastCts.Cancel();
                lastCts.Dispose();
                var cts = new CancellationTokenSource();
                lastCts = cts;
                var token = cts.Token;
                Task.Delay(interval, token).ContinueWith(_ =>
                {
                    if (!token.IsCancellationRequested)
                        action(arg);
                }, scheduler);
            };
        }
    }
}
