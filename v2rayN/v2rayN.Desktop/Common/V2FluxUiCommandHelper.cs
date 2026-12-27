namespace v2rayN.Desktop.Common;

/// <summary>
/// Executes ReactiveUI commands from fire-and-forget UI event handlers with
/// an explicit onError handler and automatic subscription disposal.
/// </summary>
public static class V2FluxUiCommandHelper
{
    public static void ExecuteSafe<TResult>(this ReactiveCommand<RxVoid, TResult>? command, string context)
        => ExecuteSafe(command, RxVoid.Default, context);

    public static void ExecuteSafe<TParam, TResult>(this ReactiveCommand<TParam, TResult>? command, TParam param, string context)
    {
        if (command is null)
        {
            return;
        }
        IDisposable? subscription = null;
        try
        {
            subscription = command.Execute(param).Subscribe(
                _ => { },
                ex =>
                {
                    subscription?.Dispose();
                    Logging.SaveLog($"UI command failed ({context}): {ex.GetType().Name}");
                },
                () => subscription?.Dispose());
        }
        catch (Exception ex)
        {
            subscription?.Dispose();
            Logging.SaveLog($"UI command dispatch failed ({context}): {ex.GetType().Name}");
        }
    }
}
