using System.Text;
using AccountabiliBuddy.Core.Ports;

namespace AccountabiliBuddy.AppChecks.Shared;

/// <summary>A data protector that only encodes (no DPAPI), so a check can read a stored document back without the real machine's keys.</summary>
internal sealed class PlainProtector : IDataProtector
{
    public byte[] Protect(string text) => Encoding.UTF8.GetBytes(text);

    public string? Unprotect(byte[] data) => Encoding.UTF8.GetString(data);
}
