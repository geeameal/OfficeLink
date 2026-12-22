// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using OfficeLink.Core;

namespace OfficeLink.Desktop;
internal sealed class SharedFolderService:IDisposable
{
    readonly CancellationTokenSource cts=new();
    readonly TcpListener listener=new(IPAddress.Any,ShareRules.Port);
    readonly SemaphoreSlim slots=new(4);
    readonly Profile profile;
    readonly ShareStore store;
    readonly X509Certificate2 cert;
    readonly Task listening;
    public SharedFolderService(Profile profile,ShareStore store)
    {
        this.profile=profile;this.store=store;
        cert=ChatProtocol.CreateTlsCertificate(profile);
        try{listener.Start();}catch{cert.Dispose();throw;}
        listening=Task.Run(()=>Listen(cts.Token));
    }
    async Task Listen(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            TcpClient client;
            try{client=await listener.AcceptTcpClientAsync(ct);}catch(OperationCanceledException){break;}catch(ObjectDisposedException){break;}catch(SocketException){break;}
            if(!slots.Wait(0)){client.Dispose();continue;}
            _=Task.Run(async()=>{
                try{using(client)using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                    timeout.CancelAfter(TimeSpan.FromHours(2));
                    await SharedFolderTransport.ReceiveAsync(profile,cert,client,store,timeout.Token);
                }}catch{}finally{slots.Release();}
            });
        }
    }
    static IPAddress Address(Peer p)=>IPAddress.TryParse(p.Address,out var ip)?ip:throw new InvalidOperationException("Colleague unavailable.");
    public async Task<ShareReply> Query(Peer peer,ShareRequest request,CancellationToken ct)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,cts.Token);
        linked.CancelAfter(TimeSpan.FromSeconds(20));
        using var clientCert=ChatProtocol.CreateTlsCertificate(profile);
        return await SharedFolderTransport.QueryAsync(profile,clientCert,Address(peer),ShareRules.Port,peer.Id,request,linked.Token);
    }
    public async Task Download(Peer peer,Guid share,string[] parts,string destination,CancellationToken ct,IProgress<long> progress)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,cts.Token);
        linked.CancelAfter(TimeSpan.FromHours(2));
        using var clientCert=ChatProtocol.CreateTlsCertificate(profile);
        await SharedFolderTransport.DownloadAsync(profile,clientCert,Address(peer),ShareRules.Port,peer.Id,share,parts,destination,linked.Token,progress);
    }
    public void Dispose()
    {
        cts.Cancel();listener.Stop();
        _=Task.Run(async()=>{
            try{await listening;for(int i=0;i<4;i++)await slots.WaitAsync();}
            catch{}finally{cert.Dispose();store.Dispose();cts.Dispose();slots.Dispose();}
        });
    }
}
