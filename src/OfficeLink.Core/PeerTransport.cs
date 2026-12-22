// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
namespace OfficeLink.Core;

public static class PeerTransport
{
    public static async Task SendAsync(Profile own, X509Certificate2 certificate, IPAddress address, int port,
        Frame frame, CancellationToken ct)
    {
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(address,port,ct);
        using var tls = new SslStream(client.GetStream(), false);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
            TargetHost = "OfficeLink",
            ClientCertificates = new X509CertificateCollection { certificate },
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            RemoteCertificateValidationCallback = (_, remote, _, _) => {
                if (remote == null) return false;
                try { ChatProtocol.Authenticate(own,remote,frame.To); return true; }
                catch { return false; }
            }
        },ct);
        await ChatProtocol.WriteAsync(tls,frame,ct);
        var ack = await ChatProtocol.ReadAsync<Ack>(tls,ct);
        if (ack.Id != frame.Id) throw new AuthenticationException("Incorrect acknowledgement");
    }
    public static async Task ReceiveAsync(Profile own, X509Certificate2 certificate, TcpClient client,
        Func<Member,Frame,bool> store, Action<Member,Frame>? onNew, CancellationToken ct)
    {
        using var tls = new SslStream(client.GetStream(), false);
        Member? remoteMember = null;
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
            ServerCertificate = certificate, ClientCertificateRequired = true,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            RemoteCertificateValidationCallback = (_, remote, _, _) => {
                if (remote == null) return false;
                try { remoteMember=ChatProtocol.Authenticate(own,remote); return true; }
                catch { return false; }
            }
        },ct);
        if (remoteMember == null) throw new AuthenticationException("No certified sender");
        var frame = await ChatProtocol.ReadAsync<Frame>(tls,ct);
        ChatProtocol.Validate(frame,remoteMember.Id,Protocol.ReadMember(own.Membership!).Id);
        var fresh=store(remoteMember,frame);
        // The acknowledgement is returned only after the local durable store succeeds.
        await ChatProtocol.WriteAsync(tls,new Ack(frame.Id),ct);
        if(fresh) onNew?.Invoke(remoteMember,frame);
    }
}
