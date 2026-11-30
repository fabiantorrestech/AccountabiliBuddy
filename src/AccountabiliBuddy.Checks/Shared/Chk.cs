namespace AccountabiliBuddy.Checks.Shared;

/// <summary>A check callback with an optional detail (the group session and device role checks pass it down to their parts).</summary>
internal delegate void Chk(string name, bool ok, string detail = "");
