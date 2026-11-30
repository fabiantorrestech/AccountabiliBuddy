namespace AccountabiliBuddy.AppChecks.Shared;

internal sealed class ActionDisposable(Action onDispose) : IDisposable
{
    public void Dispose() => onDispose();
}
