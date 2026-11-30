namespace AccountabiliBuddy.AppChecks.Shared;

internal sealed class NoGlobalHotkey : AccountabiliBuddy.Core.Ports.IGlobalHotkey
{
    public event EventHandler? Pressed
    {
        add { }
        remove { }
    }

    public bool TryRegister(AccountabiliBuddy.Core.Domain.HotkeyChord chord, out string? error)
    {
        error = null;
        return true;
    }

    public void Unregister()
    {
    }
}
