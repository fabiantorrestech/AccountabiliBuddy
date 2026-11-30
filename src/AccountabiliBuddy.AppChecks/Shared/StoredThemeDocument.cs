namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>R1a: the "theme" document's two fields the toggle writes.</summary>
internal sealed record StoredThemeDocument(int? Choice, string? Theme);
