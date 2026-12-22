// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OfficeLink.Core;

public record Request(string Name, byte[] PublicKey);
public record Member(Guid Office, Guid Id, string Name, byte[] PublicKey, long Expires);
public record Certificate(byte[] Body, byte[] Signature);
public record Approval(string OfficeName, byte[] RootPublic, byte[] DiscoveryKey, Certificate Certificate);
public record Profile(string Name, byte[] PrivateKey, Approval? Membership, byte[]? RootPrivate);
public record Presence(Certificate Certificate, long Sent, Guid Nonce);
public record SignedPresence(byte[] Body, byte[] Signature);
public record Peer(Guid Id, string Name, DateTimeOffset Seen, string? Address = null);
public static class Protocol
{
    public static byte[] Encode<T>(T data) => JsonSerializer.SerializeToUtf8Bytes(data);
    public static T Decode<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(bytes) ?? throw new FormatException("Missing data");
    public static string Token<T>(T data) => Convert.ToBase64String(Encode(data));
    public static T Untoken<T>(string token)
    {
        if (token.Length > 12000) throw new FormatException("Token too long");
        return Decode<T>(Convert.FromBase64String(token));
    }
    private static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static byte[] Public(byte[] privateKey)
    {
        using var key = NewKey();
        key.ImportPkcs8PrivateKey(privateKey, out _);
        return key.ExportSubjectPublicKeyInfo();
    }
    private static byte[] Sign(byte[] keyBytes, byte[] data)
    {
        using var key = NewKey();
        key.ImportPkcs8PrivateKey(keyBytes, out _);
        return key.SignData(data, HashAlgorithmName.SHA256);
    }
    private static bool Verify(byte[] keyBytes, byte[] data, byte[] signature)
    {
        using var key = NewKey();
        key.ImportSubjectPublicKeyInfo(keyBytes, out var read);
        return read == keyBytes.Length && key.KeySize == 256 && key.VerifyData(data, signature, HashAlgorithmName.SHA256);
    }
    private static string Name(string s)
    {
        s = s.Trim();
        if (s.Length is < 1 or > 64 || s.Any(char.IsControl)) throw new FormatException("Use a name of 1–64 characters.");
        return s;
    }
    public static Profile NewRequest(string name)
    {
        using var k = NewKey();
        return new(Name(name), k.ExportPkcs8PrivateKey(), null, null);
    }
    public static Request GetRequest(Profile p) => new(p.Name, Public(p.PrivateKey));
    public static Profile CreateOffice(string office, string employee)
    {
        using var root = NewKey();
        var p = NewRequest(employee);
        var cert = Issue(Guid.NewGuid(), GetRequest(p), root.ExportPkcs8PrivateKey());
        return p with { RootPrivate = root.ExportPkcs8PrivateKey(),
            Membership = new(Name(office), root.ExportSubjectPublicKeyInfo(), RandomNumberGenerator.GetBytes(32), cert) };
    }
    private static Certificate Issue(Guid office, Request req, byte[] root)
    {
        using var k = NewKey();
        k.ImportSubjectPublicKeyInfo(req.PublicKey, out var read);
        if (read != req.PublicKey.Length || k.KeySize != 256) throw new FormatException("Invalid member key");
        var body = Encode(new Member(office, Guid.NewGuid(), Name(req.Name), req.PublicKey,
            DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds()));
        return new(body, Sign(root, body));
    }
    public static Approval Approve(Profile admin, Request req)
    {
        if (admin.RootPrivate == null || admin.Membership == null) throw new InvalidOperationException("Administrator required");
        return admin.Membership with { Certificate = Issue(ReadMember(admin.Membership).Office, req, admin.RootPrivate) };
    }
    public static Member ReadMember(Approval a) => ValidateCertificate(a.Certificate, a.RootPublic, DateTimeOffset.UtcNow);
    public static Member ValidateCertificate(Certificate cert, byte[] root, DateTimeOffset now)
    {
        if (!Verify(root, cert.Body, cert.Signature)) throw new CryptographicException("Invalid office signature");
        var member = Decode<Member>(cert.Body);
        if (member.Expires <= now.ToUnixTimeSeconds()) throw new CryptographicException("Membership expired");
        Name(member.Name);
        return member;
    }
    public static string Fingerprint(Approval a) =>
        Convert.ToHexString(SHA256.HashData(a.RootPublic));
    public static Profile Accept(Profile pending, Approval a)
    {
        if (pending.Membership != null) throw new InvalidOperationException("Already enrolled");
        if (a.DiscoveryKey.Length != 32) throw new CryptographicException("Invalid discovery key");
        Name(a.OfficeName);
        var member = ReadMember(a);
        if (!CryptographicOperations.FixedTimeEquals(Public(pending.PrivateKey), member.PublicKey) || member.Name != pending.Name)
            throw new CryptographicException("Approval belongs to a different identity");
        return pending with { Membership = a };
    }
    public static byte[] Announce(Profile p, DateTimeOffset now)
    {
        var a = p.Membership ?? throw new InvalidOperationException("Not enrolled");
        var body = Encode(new Presence(a.Certificate, now.ToUnixTimeSeconds(), Guid.NewGuid()));
        return Seal(a.DiscoveryKey, Encode(new SignedPresence(body, Sign(p.PrivateKey, body))));
    }
    public static Peer Receive(Profile own, byte[] packet, DateTimeOffset now)
    {
        var a = own.Membership ?? throw new InvalidOperationException("Not enrolled");
        if (packet.Length > 8192) throw new FormatException("Packet too large");
        var signed = Decode<SignedPresence>(Open(a.DiscoveryKey, packet));
        var presence = Decode<Presence>(signed.Body);
        var member = ValidateCertificate(presence.Certificate, a.RootPublic, now);
        if (member.Office != ReadMember(a).Office ||
            presence.Sent < now.ToUnixTimeSeconds() - 12 || presence.Sent > now.ToUnixTimeSeconds() + 12 ||
            !Verify(member.PublicKey, signed.Body, signed.Signature))
            throw new CryptographicException("Invalid presence");
        return new(member.Id, member.Name, DateTimeOffset.FromUnixTimeSeconds(presence.Sent));
    }
    public static byte[] Seal(byte[] key, byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(nonce, plain, cipher, tag, "OfficeLink-preview-v1"u8);
        return [.. nonce, .. tag, .. cipher];
    }
    public static byte[] Open(byte[] key, byte[] packet)
    {
        if (packet.Length < 28) throw new FormatException("Truncated");
        var plain = new byte[packet.Length - 28];
        using var gcm = new AesGcm(key, 16);
        gcm.Decrypt(packet.AsSpan(0,12), packet.AsSpan(28), packet.AsSpan(12,16), plain, "OfficeLink-preview-v1"u8);
        return plain;
    }
}
