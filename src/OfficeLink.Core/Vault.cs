// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
namespace OfficeLink.Core;

public static class Vault
{
    private static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 600000, HashAlgorithmName.SHA256, 32);
    public static byte[] Lock(Profile profile, string password)
    {
        if (password.Length < 12) throw new ArgumentException("Choose a passphrase of at least 12 characters.");
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Derive(password, salt);
        try { return [.. salt, .. Protocol.Seal(key, Protocol.Encode(profile))]; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    public static Profile Unlock(byte[] data, string password)
    {
        if (data.Length is < 44 or > 100000) throw new FormatException("Invalid profile");
        var key = Derive(password, data[..16]);
        try { return Protocol.Decode<Profile>(Protocol.Open(key, data[16..])); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
