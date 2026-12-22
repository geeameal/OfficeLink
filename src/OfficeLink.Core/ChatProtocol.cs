// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace OfficeLink.Core;

public record ChatMessage(Guid Id, Guid Sender, Guid[] Members, long Sent, string Text);
public record Frame(Guid Id, string Kind, Guid From, Guid To, ChatMessage? Message, Guid? SeenId);
public record Ack(Guid Id);
public static class ChatProtocol
{
    public const int Port = 42077;
    public const int MaxFrame = 65536;
    public const string MembershipOid = "1.3.6.1.4.1.32473.1.1";
    public static Guid[] Roster(IEnumerable<Guid> members)
    {
        var ids = members.Distinct().OrderBy(x => x).ToArray();
        if (ids.Length is < 2 or > 32 || ids.Contains(Guid.Empty)) throw new FormatException("Select 1–31 colleagues.");
        return ids;
    }
    public static string Conversation(IEnumerable<Guid> members) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", Roster(members)))));
    public static void Validate(Frame frame, Guid sender, Guid recipient)
    {
        if (frame.Id == Guid.Empty || sender == recipient || frame.From != sender || frame.To != recipient)
            throw new CryptographicException("Incorrect message identity");
        if (frame.Kind == "message")
        {
            var m = frame.Message ?? throw new FormatException("Missing message");
            if (frame.SeenId != null || m.Id != frame.Id || m.Sender != sender || m.Members == null ||
                m.Members.Length is < 2 or > 32 || !Roster(m.Members).SequenceEqual(m.Members) ||
                !m.Members.Contains(sender) || !m.Members.Contains(recipient) ||
                string.IsNullOrWhiteSpace(m.Text) || m.Text.Length > 4000 ||
                m.Sent < 0 || m.Sent > DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds())
                throw new FormatException("Malformed message");
        }
        else if (frame.Kind == "seen")
        {
            if (frame.Message != null || frame.SeenId == null || frame.SeenId == Guid.Empty)
                throw new FormatException("Malformed receipt");
        }
        else throw new FormatException("Unknown operation");
    }
    // TLS proves possession of the device key; the embedded office-signed
    // membership binds that key to the employee and the office.
    public static X509Certificate2 CreateTlsCertificate(Profile profile)
    {
        var a = profile.Membership ?? throw new InvalidOperationException("Enrollment required");
        var member = Protocol.ReadMember(a);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(profile.PrivateKey, out _);
        var req = new CertificateRequest("CN=OfficeLink", ecdsa, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509Extension(MembershipOid, Protocol.Encode(a.Certificate), false));
        var now = DateTimeOffset.UtcNow;
        using var generated = req.CreateSelfSigned(now.AddMinutes(-5), DateTimeOffset.FromUnixTimeSeconds(member.Expires));
        var pfx = generated.Export(X509ContentType.Pkcs12, (string?)null);
        try { return X509CertificateLoader.LoadPkcs12(pfx, (string?)null, X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }
    public static Member Authenticate(Profile own, X509Certificate certificate, Guid? expectedId = null)
    {
        var a = own.Membership ?? throw new CryptographicException("Not enrolled");
        using var x = new X509Certificate2(certificate);
        var now = DateTimeOffset.UtcNow;
        if (now.UtcDateTime < x.NotBefore.ToUniversalTime() || now.UtcDateTime >= x.NotAfter.ToUniversalTime())
            throw new CryptographicException("TLS certificate expired");
        var ext = x.Extensions[MembershipOid] ?? throw new CryptographicException("No office membership");
        if (ext.RawData.Length > 8192) throw new CryptographicException("Invalid extension");
        var m = Protocol.ValidateCertificate(Protocol.Decode<Certificate>(ext.RawData), a.RootPublic, now);
        using var key = x.GetECDsaPublicKey() ?? throw new CryptographicException("Invalid TLS key");
        if (m.Office != Protocol.ReadMember(a).Office || m.Id == Protocol.ReadMember(a).Id ||
            (expectedId.HasValue && m.Id != expectedId.Value) ||
            !CryptographicOperations.FixedTimeEquals(m.PublicKey, key.ExportSubjectPublicKeyInfo()))
            throw new CryptographicException("TLS identity mismatch");
        return m;
    }
    public static async Task WriteAsync<T>(Stream stream, T obj, CancellationToken ct)
    {
        var bytes = Protocol.Encode(obj);
        if (bytes.Length is < 1 or > MaxFrame) throw new FormatException("Message exceeds protocol size");
        var header = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken ct)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, ct);
        var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is < 1 or > MaxFrame) throw new FormatException("Message exceeds protocol size");
        var bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, ct);
        return Protocol.Decode<T>(bytes);
    }
}
