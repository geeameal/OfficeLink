// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OfficeLink.Core;

public static class FileTransport
{
    private static async Task<SslStream> ConnectAsync(Profile own,X509Certificate2 cert,TcpClient client,IPAddress address,int port,Guid peer,CancellationToken ct)
    {
        await client.ConnectAsync(address,port,ct);
        var tls=new SslStream(client.GetStream(),false);
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{
                TargetHost="OfficeLink",ClientCertificates=new X509CertificateCollection{cert},
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback=(_,remote,_,_)=>{
                    try{if(remote==null)return false;ChatProtocol.Authenticate(own,remote,peer);return true;}catch{return false;}
                }
            },ct);
            return tls;
        }
        catch{tls.Dispose();throw;}
    }
    public static async Task ControlAsync(Profile own,X509Certificate2 cert,IPAddress address,int port,FilePending pending,CancellationToken ct)
    {
        using var tcp=new TcpClient(AddressFamily.InterNetwork);
        using var tls=await ConnectAsync(own,cert,tcp,address,port,pending.Peer,ct);
        await ChatProtocol.WriteAsync(tls,new FileCommand("control",pending.Control),ct);
        var ack=await ChatProtocol.ReadAsync<Ack>(tls,ct);
        if(ack.Id!=pending.Control.EventId)throw new AuthenticationException("Incorrect file event acknowledgement.");
    }
    public static async Task PullAsync(Profile own,X509Certificate2 cert,IPAddress address,int port,TransferStore store,TransferItem item,CancellationToken ct,CancellationToken? verification=null)
    {
        if(item.Outgoing||item.Destination==null||!store.Active(item.Offer.Id))throw new InvalidOperationException("Inactive download.");
        var part=FileRules.Partial(item);
        if(!item.OwnsPartial)
        {
            using(var created=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
            // A crash before ownership persists leaves a uniquely named orphan, deliberately not automatically deleted.
            store.OwnPartial(item.Offer.Id);
            item=store.Get(item.Offer.Id);
        }
        if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)throw new IOException("Staging path is a reparse point.");
        long offset;
        using(var stream=new FileStream(part,FileMode.Open,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
        {
            offset=stream.Length;
            if(offset>item.Offer.Bytes){store.Fail(item.Offer.Id,"Partial exceeded offered size.");return;}
            if(offset<item.Offer.Bytes||item.Offer.Bytes==0)
            {
                stream.Position=offset;
                using var tcp=new TcpClient(AddressFamily.InterNetwork);
                using var tls=await ConnectAsync(own,cert,tcp,address,port,item.Offer.Sender,ct);
                await ChatProtocol.WriteAsync(tls,new FileCommand("pull",TransferId:item.Offer.Id,Offset:offset),ct);
                var reply=await ChatProtocol.ReadAsync<FileReply>(tls,ct);
                if(!reply.Ok)throw new IOException(reply.Error??"Source is not available.");
                var expected=Math.Min(FileRules.Segment,item.Offer.Bytes-offset);
                if(reply.Count!=expected)throw new FormatException("Unexpected segment size.");
                var buffer=new byte[65536];
                long left=reply.Count;
                while(left>0)
                {
                    ct.ThrowIfCancellationRequested();
                    if(!store.Active(item.Offer.Id))throw new OperationCanceledException("Transfer no longer accepted.");
                    var got=await tls.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,left)),ct);
                    if(got==0)throw new EndOfStreamException("Interrupted file segment.");
                    await stream.WriteAsync(buffer.AsMemory(0,got),ct);left-=got;
                }
                await stream.FlushAsync(ct);
                offset=stream.Length;
            }
        }
        if(offset==item.Offer.Bytes&&store.Active(item.Offer.Id))
        {
            string hash;
            using(var input=new FileStream(part,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan))
            { hash=Convert.ToHexString(await SHA256.HashDataAsync(input,verification??ct)); }
            if(!string.Equals(hash,item.Offer.Sha256,StringComparison.OrdinalIgnoreCase)){store.Fail(item.Offer.Id,"SHA-256 mismatch; original and completed downloads were not modified.");return;}
            store.Complete(item.Offer.Id,hash);
        }
    }
    public static async Task ReceiveAsync(Profile own,X509Certificate2 cert,TcpClient client,TransferStore store,Action? notify,CancellationToken ct)
    {
        using var tls=new SslStream(client.GetStream(),false);
        Member? member=null;
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{
            ServerCertificate=cert,ClientCertificateRequired=true,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
            CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
            RemoteCertificateValidationCallback=(_,remote,_,_)=>{
                try{if(remote==null)return false;member=ChatProtocol.Authenticate(own,remote);return true;}catch{return false;}
            }
        },ct);
        if(member==null)throw new AuthenticationException("No approved peer.");
        var command=await ChatProtocol.ReadAsync<FileCommand>(tls,ct);
        if(command.Kind=="control")
        {
            var c=command.Control??throw new FormatException("Missing file event.");
            var fresh=store.Receive(member.Id,c);
            await ChatProtocol.WriteAsync(tls,new Ack(c.EventId),ct);
            if(fresh)notify?.Invoke();
            return;
        }
        if(command.Kind!="pull")throw new FormatException("Unknown transfer request.");
        TransferItem item;
        try{item=store.Get(command.TransferId);}catch(InvalidOperationException){await ChatProtocol.WriteAsync(tls,new FileReply(false,Error:"Unknown transfer."),ct);return;}
        // Authorization is based on the TLS-certified peer and the exact recipient-scoped offer.
        if(!item.Outgoing||item.Offer.Recipient!=member.Id||item.Source==null||!store.Active(item.Offer.Id)||
            command.Offset<0||command.Offset>item.Offer.Bytes)
        {await ChatProtocol.WriteAsync(tls,new FileReply(false,Error:"Transfer not available to this recipient."),ct);return;}
        FileStream input;
        try
        {
            input=new FileStream(item.Source,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
        }
        catch(IOException){store.Fail(item.Offer.Id,"Original unavailable; send it again.");await ChatProtocol.WriteAsync(tls,new FileReply(false,Error:"Original unavailable."),ct);return;}
        using(input)
        {
            if(input.Length!=item.Offer.Bytes||File.GetLastWriteTimeUtc(item.Source).Ticks!=item.SourceModified)
            {store.Fail(item.Offer.Id,"Original changed; send it again.");await ChatProtocol.WriteAsync(tls,new FileReply(false,Error:"Original changed."),ct);return;}
            var remaining=Math.Min(FileRules.Segment,item.Offer.Bytes-command.Offset);
            input.Position=command.Offset;
            await ChatProtocol.WriteAsync(tls,new FileReply(true,remaining),ct);
            var buffer=new byte[65536];
            while(remaining>0)
            {
                ct.ThrowIfCancellationRequested();
                if(!store.Active(item.Offer.Id))throw new OperationCanceledException("Offer expired or cancelled.");
                var n=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(remaining,buffer.Length)),ct);
                if(n==0)throw new EndOfStreamException("Source changed.");
                await tls.WriteAsync(buffer.AsMemory(0,n),ct);remaining-=n;
            }
            await tls.FlushAsync(ct);
        }
    }
}
