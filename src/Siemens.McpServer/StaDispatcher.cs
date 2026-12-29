using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Siemens.McpServer
{
    /// <summary>
    /// TIA Portal Openness 专用的单线程 STA 调度器。
    /// </summary>
    internal sealed class StaDispatcher : IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>();
        private readonly Thread _thread;
        private bool _disposed;

        public StaDispatcher()
        {
            _thread = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "TIA-STA-Dispatcher"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        public Task<T> InvokeAsync<T>(Func<T> func)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(StaDispatcher));

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add(() =>
            {
                try
                {
                    tcs.SetResult(func());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });
            return tcs.Task;
        }

        private void RunLoop()
        {
            foreach (var action in _queue.GetConsumingEnumerable())
            {
                action();
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _queue.CompleteAdding();
            _thread.Join(1000);
            _queue.Dispose();
        }
    }
}
