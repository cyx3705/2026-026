using HistoryVulcan.Core.Logging;
using HistoryVulcan.Core.Modules;

namespace HistoryAurora.Module;

/// <summary>将需要前端调度的回调串行执行，不依赖窗口或 UI 框架。</summary>
internal sealed class WebSynchronizationContext(IModuleLog log) : SynchronizationContext, IDisposable
{
    private readonly ConcurrentExclusiveSchedulerPair _scheduler = new(TaskScheduler.Default, 1);

    public override void Post(SendOrPostCallback callback, object? state)
        => Enqueue(callback, state, reportFailure: true);

    public override void Send(SendOrPostCallback callback, object? state)
    {
        if (Current == this)
        {
            callback(state);
            return;
        }

        Enqueue(callback, state, reportFailure: false).GetAwaiter().GetResult();
    }

    private Task Enqueue(SendOrPostCallback callback, object? state, bool reportFailure)
        => Task.Factory.StartNew(() =>
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                callback(state);
            }
            catch (Exception ex) when (reportFailure)
            {
                log.Log(ShellLogLevel.Error, "aurora.frontend", $"前端回调失败：{ex.GetType().Name}");
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, _scheduler.ExclusiveScheduler);

    public void Dispose() => _scheduler.Complete();
}