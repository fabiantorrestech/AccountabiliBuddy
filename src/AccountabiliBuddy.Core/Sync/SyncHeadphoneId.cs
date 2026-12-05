using System.Security.Cryptography;
using System.Text;

namespace AccountabiliBuddy.Core.Sync;

/// <summary>
/// The id of a pair of Bluetooth headphones in a sync file (ADR 96), the same on the phone (android/shared SyncHeadphoneId): the same
/// headphones give the same id on every device of the group, and nothing outside the group can turn it back into the address or match
/// it across groups. Derivation: <c>labelKey = HMAC-SHA256(groupKey, UTF-8 "ab.headphone.v1")</c>, then
/// <c>id = lower-case hex of the first 16 bytes of HMAC-SHA256(labelKey, UTF-8 address)</c>, where the group key is the sync key's
/// 32-byte AES key (<see cref="SyncKey.Key"/>) and the address is written "AA:BB:CC:DD:EE:FF" (upper case, colons). Pure.
/// </summary>
public static class SyncHeadphoneId
{
    private const int IdBytes = 16;
    private const int AddressHexLength = 12;
    private static readonly byte[] Label = Encoding.UTF8.GetBytes("ab.headphone.v1");

    /// <summary>The id for the headphones at <paramref name="address"/> in the group whose AES key is <paramref name="groupKey"/>; null when it isn't a usable address.</summary>
    public static string? Of(byte[] groupKey, string address)
    {
        string? normalized = Normalize(address);
        if (normalized is null)
        {
            return null;
        }

        byte[] labelKey = HMACSHA256.HashData(groupKey, Label);
        byte[] full = [];
        try
        {
            full = HMACSHA256.HashData(labelKey, Encoding.UTF8.GetBytes(normalized));
            return Convert.ToHexStringLower(full, 0, IdBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(labelKey);
            CryptographicOperations.ZeroMemory(full);
        }
    }

    /// <summary>
    /// The address as "AA:BB:CC:DD:EE:FF" from any case with colons or dashes (or none); null for anything else, or all zeros.
    /// </summary>
    public static string? Normalize(string? address)
    {
        if (address is null)
        {
            return null;
        }

        string hex = new(address.Trim().Where(c => c is not (':' or '-')).ToArray());
        if (hex.Length != AddressHexLength || !hex.All(Uri.IsHexDigit))
        {
            return null;
        }

        string upper = hex.ToUpperInvariant();
        if (upper.All(c => c == '0'))
        {
            return null;
        }

        return string.Join(':', Enumerable.Range(0, AddressHexLength / 2).Select(i => upper.Substring(i * 2, 2)));
    }

    /// <summary>A 48-bit Bluetooth address (as Windows gives it) written "AA:BB:CC:DD:EE:FF"; null for zero.</summary>
    public static string? FromNumber(ulong address) => address == 0 ? null : Normalize(address.ToString("X12"));
}
