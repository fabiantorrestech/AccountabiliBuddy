namespace AccountabiliBuddy.AppChecks.Shared;

internal sealed class NoCursorPosition : AccountabiliBuddy.Core.Ports.ICursorPosition
{
    public (int X, int Y)? Get() => null;
}
