namespace AccountabiliBuddy.App.Controls;

/// <summary>A page with the shared <see cref="PageHeader"/> (Today, Tasks, Goals): its title fades in place when the tab switches.</summary>
public interface IHasPageHeader
{
    PageHeader Header { get; }
}
