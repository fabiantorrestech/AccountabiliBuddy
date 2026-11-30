namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>R4 review: a protector of another PC: opens only what it sealed, never this PC's DPAPI blobs.</summary>
internal sealed class OtherPcProtector : AccountabiliBuddy.Core.Ports.IDataProtector
{
    private const string Prefix = "OTHER-PC:";

    public byte[] Protect(string text) => System.Text.Encoding.UTF8.GetBytes(Prefix + text);

    public string? Unprotect(byte[] data)
    {
        string text = System.Text.Encoding.UTF8.GetString(data);
        return text.StartsWith(Prefix, StringComparison.Ordinal) ? text[Prefix.Length..] : null;
    }
}
