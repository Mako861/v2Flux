namespace v2rayN.Desktop.Common;

/// <summary>
/// Executes ReactiveUI commands from fire-and-forget UI event handlers with
/// an explicit onError handler and automatic subscription disposal.
/// </summary>
public static class V2FluxUiCommandHelper
{
    private sealed class SingleAssignmentSubscription : IDisposable
    {
        private IDisposable? _target;
        private int _disposed;

        public void Set(IDisposable? disposable)
        {
            var prev = Interlocked.CompareExchange(ref _target, disposable, null);
            if (prev is not null)
            {
                disposable?.Dispose();
                return;
            }
            if (Volatile.Read(ref _disposed) != 0)
            {
                Interlocked.Exchange(ref _target, null)?.Dispose();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Exchange(ref _target, null)?.Dispose();
            }
        }
    }

    public static void ExecuteSafe<TResult>(this ReactiveCommand<RxVoid, TResult>? command, string context, Action<TResult>? onNext = null)
        => ExecuteSafe(command, RxVoid.Default, context, onNext);

    public static void ExecuteSafe<TParam, TResult>(this ReactiveCommand<TParam, TResult>? command, TParam param, string context, Action<TResult>? onNext = null)
    {
        if (command is null)
        {
            return;
        }
        var subscription = new SingleAssignmentSubscription();
        try
        {
            subscription.Set(command.Execute(param).Subscribe(
                value =>
                {
                    try
                    {
                        onNext?.Invoke(value);
                    }
                    catch (Exception ex)
                    {
                        Logging.SaveLog($"UI command callback failed ({context})", ex);
                    }
                },
                ex =>
                {
                    subscription.Dispose();
                    Logging.SaveLog($"UI command failed ({context})", ex);
                },
                () => subscription.Dispose()));
        }
        catch (Exception ex)
        {
            subscription.Dispose();
            Logging.SaveLog($"UI command dispatch failed ({context})", ex);
        }
    }
}
