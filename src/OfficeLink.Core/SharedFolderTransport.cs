// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OfficeLink.Core;

public static class SharedFolderTransport
{
    static async Task<SslStream> Connect(Profile own,X509Certificate2 cert,TcpClient tcp,IPAddress ip,int port,Guid peer,CancellationToken ct)
    {
        await tcp.ConnectAsync(ip,port,ct);
        var tls=new SslStream(tcp.GetStream(),false);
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
        }catch{tls.Dispose();throw;}
    }
    public static async Task<ShareReply> QueryAsync(Profile own,X509Certificate2 cert,IPAddress ip,int port,Guid peer,ShareRequest request,CancellationToken ct)
    {
        if(request.Action is not ("catalog" or "list"))throw new ArgumentException("Invalid query.");
        using var tcp=new TcpClient(AddressFamily.InterNetwork);
        using var tls=await Connect(own,cert,tcp,ip,port,peer,ct);
        await ChatProtocol.WriteAsync(tls,request,ct);
        var reply=await ChatProtocol.ReadAsync<ShareReply>(tls,ct);
        if(!reply.Ok)throw new IOException(reply.Error??"Folder unavailable.");
        return reply;
    }
    public static async Task DownloadAsync(Profile own,X509Certificate2 cert,IPAddress ip,int port,Guid peer,Guid share,string[] parts,string destination,CancellationToken ct,IProgress<long>? progress=null)
    {
        if(parts.Length==0||parts.Any(x=>!ShareRules.ValidPart(x)))throw new ArgumentException("Invalid file path.");
        destination=Path.GetFullPath(destination);
        if(File.Exists(destination)||Directory.Exists(destination))throw new IOException("Choose a new filename; existing files are never replaced.");
        var part=Path.Combine(Path.GetDirectoryName(destination)!,".officelink-"+Guid.NewGuid().ToString("N")+".partial");
        bool owned=false;
        try
        {
            using var tcp=new TcpClient(AddressFamily.InterNetwork);
            using var tls=await Connect(own,cert,tcp,ip,port,peer,ct);
            await ChatProtocol.WriteAsync(tls,new ShareRequest("download",share,parts),ct);
            var reply=await ChatProtocol.ReadAsync<ShareReply>(tls,ct);
            if(!reply.Ok)throw new IOException(reply.Error??"File unavailable.");
            if(reply.Bytes<0||reply.Hash==null||reply.Hash.Length!=64)throw new FormatException("Invalid download metadata.");
            using var hasher=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using(var output=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
            {
                owned=true;
                var buffer=new byte[65536];
                long left=reply.Bytes;
                while(left>0)
                {
                    var got=await tls.ReadAsync(buffer.AsMemory(0,(int)Math.Min(left,buffer.Length)),ct);
                    if(got==0)throw new EndOfStreamException("Interrupted shared-folder download.");
                    await output.WriteAsync(buffer.AsMemory(0,got),ct);
                    hasher.AppendData(buffer,0,got);left-=got;
                    progress?.Report(reply.Bytes-left);
                }
                await output.FlushAsync(ct);
            }
            var hash=Convert.ToHexString(hasher.GetHashAndReset());
            if(!string.Equals(hash,reply.Hash,StringComparison.OrdinalIgnoreCase))throw new IOException("File integrity check failed.");
            ct.ThrowIfCancellationRequested();
            File.Move(part,destination,false);owned=false;
            // The saved file is valid even if the host disconnects before acknowledging the receipt.
            try{await ChatProtocol.WriteAsync(tls,new ShareReceipt(hash),ct);}catch(IOException){}catch(OperationCanceledException){}
        }
        finally{if(owned&&File.Exists(part))try{File.Delete(part);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    public static async Task ReceiveAsync(Profile own,X509Certificate2 cert,TcpClient client,ShareStore store,CancellationToken ct)
    {
        using var tls=new SslStream(client.GetStream(),false);
        Member? member=null;
        ShareRequest request;
        using(var hello=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            hello.CancelAfter(TimeSpan.FromSeconds(12));
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{
                ServerCertificate=cert,ClientCertificateRequired=true,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback=(_,remote,_,_)=>{
                    try{if(remote==null)return false;member=ChatProtocol.Authenticate(own,remote);return true;}catch{return false;}
                }
            },hello.Token);
            if(member==null)throw new AuthenticationException("No approved peer.");
            request=await ChatProtocol.ReadAsync<ShareRequest>(tls,hello.Token);
        }
        var actor=member!.Id;
        if(request.Action=="catalog")
        {
            var items=store.Catalog(actor,request.Offset,out var more);
            await ChatProtocol.WriteAsync(tls,new ShareReply(true,Shares:items,More:more),ct);return;
        }
        var parts=request.Parts??[];
        FolderShare share;
        try{share=store.Authorize(request.ShareId,actor);}
        catch(UnauthorizedAccessException){await ChatProtocol.WriteAsync(tls,new ShareReply(false,"Share unavailable."),ct);return;}
        if(request.Action=="list")
        {
            ShareReply reply;
            try
            {
                var entries=ShareRules.List(share,parts,request.Offset,out var more);
                store.Authorize(share.Id,actor);
                store.Audit(share.Id,actor,"Directory viewed",ShareRules.Relative(parts));
                reply=new(true,Entries:entries,More:more);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
            {reply=new(false,"Directory unavailable.");}
            await ChatProtocol.WriteAsync(tls,reply,ct);return;
        }
        if(request.Action!="download")throw new FormatException("Unknown shared-folder request.");
        FileStream? input=null;
        string hash;
        try
        {
            if(parts.Length==0)throw new IOException("Not a file.");
            var source=ShareRules.Resolve(share,parts,false);
            input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
            hash=Convert.ToHexString(await SHA256.HashDataAsync(input,ct));
            input.Position=0;
            store.Authorize(share.Id,actor);
            store.Audit(share.Id,actor,"Download started",ShareRules.Relative(parts),input.Length);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {input?.Dispose();await ChatProtocol.WriteAsync(tls,new ShareReply(false,"File unavailable."),ct);return;}
        catch{input?.Dispose();throw;}
        using(input)
        {
            var length=input.Length;
            await ChatProtocol.WriteAsync(tls,new ShareReply(true,Bytes:length,Hash:hash),ct);
            var buffer=new byte[65536];long remaining=length;
            while(remaining>0)
            {
                ct.ThrowIfCancellationRequested();store.Authorize(share.Id,actor);
                var got=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(remaining,buffer.Length)),ct);
                if(got==0)throw new EndOfStreamException("Source changed.");
                await tls.WriteAsync(buffer.AsMemory(0,got),ct);remaining-=got;
            }
            store.Audit(share.Id,actor,"File bytes served",ShareRules.Relative(parts),length);
            using var receiptTimeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            receiptTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var receipt=await ChatProtocol.ReadAsync<ShareReceipt>(tls,receiptTimeout.Token);
                if(string.Equals(receipt.Hash,hash,StringComparison.OrdinalIgnoreCase))
                    store.Audit(share.Id,actor,"Recipient reported verified download",ShareRules.Relative(parts),length);
            }
            catch(IOException){}catch(OperationCanceledException){}
        }
    }
}
