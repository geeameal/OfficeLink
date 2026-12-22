// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using OfficeLink.Core;

namespace OfficeLink.Desktop;
internal sealed class FileMessenger:IDisposable
{
    private readonly CancellationTokenSource cts=new();
    private readonly TcpListener listener=new(IPAddress.Any,FileRules.Port);
    private readonly SemaphoreSlim slots=new(4);
    private readonly Profile profile;
    private readonly TransferStore store;
    private readonly Func<List<Peer>> peers;
    private readonly Action notify;
    private readonly X509Certificate2 cert;
    private readonly Task listening,working;
    public string? Error{get;private set;}
    public CancellationToken Token=>cts.Token;
    public FileMessenger(Profile profile,TransferStore store,Func<List<Peer>> peers,Action notify)
    {
        this.profile=profile;this.store=store;this.peers=peers;this.notify=notify;
        cert=ChatProtocol.CreateTlsCertificate(profile);
        try{listener.Start();}catch{cert.Dispose();throw;}
        listening=Task.Run(()=>Listen(cts.Token));working=Task.Run(()=>Work(cts.Token));
    }
    private async Task Listen(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            TcpClient client;
            try{client=await listener.AcceptTcpClientAsync(ct);}catch(OperationCanceledException){break;}catch(ObjectDisposedException){break;}catch(SocketException){break;}
            if(!slots.Wait(0)){client.Dispose();continue;}
            _=Task.Run(async()=>{
                try{using(client)using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct)){timeout.CancelAfter(TimeSpan.FromMinutes(2));await FileTransport.ReceiveAsync(profile,cert,client,store,notify,timeout.Token);}}
                catch{}finally{slots.Release();}
            });
        }
    }
    private async Task Work(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            bool advanced=false;
            try
            {
                store.Expire();store.Cleanup();
                var available=peers().Where(p=>p.Address!=null).ToDictionary(p=>p.Id);
                var snapshot=store.Snapshot();
                // One pending control per peer per pass, in FIFO order.
                foreach(var p in snapshot.Outbox.GroupBy(x=>x.Peer).Select(g=>g.First()).Take(32))
                {
                    if(ct.IsCancellationRequested)break;
                    if(!available.TryGetValue(p.Peer,out var peer)||!IPAddress.TryParse(peer.Address,out var address))continue;
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(7));
                    try{await FileTransport.ControlAsync(profile,cert,address,FileRules.Port,p,timeout.Token);store.Confirm(p);advanced=true;}
                    catch(Exception)when(!ct.IsCancellationRequested){Error="Some file events are waiting for a reachable peer.";}
                }
                // Each authenticated segment is streamed, not read into memory as a whole file.
                foreach(var i in store.Snapshot().Items.Where(i=>!i.Outgoing&&i.Status=="Accepted").Take(16))
                {
                    if(ct.IsCancellationRequested)break;
                    if(!available.TryGetValue(i.Offer.Sender,out var peer)||!IPAddress.TryParse(peer.Address,out var address))continue;
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    // Two minutes per segment, so very slow links resume rather than holding the connection indefinitely.
                    timeout.CancelAfter(TimeSpan.FromMinutes(2));
                    try{await FileTransport.PullAsync(profile,cert,address,FileRules.Port,store,i,timeout.Token,ct);advanced=true;Error=null;}
                    catch(Exception e)when(!ct.IsCancellationRequested){Error="Transfer waiting/retrying: "+e.Message;}
                }
            }
            catch(Exception)when(ct.IsCancellationRequested){break;}
            catch(Exception e){Error="Transfer service: "+e.Message;}
            try{await Task.Delay(advanced?50:1200,ct);}catch(OperationCanceledException){break;}
        }
    }
    public void Dispose()
    {
        cts.Cancel();listener.Stop();
        _=Task.Run(async()=>{
            try{await Task.WhenAll(listening,working);for(int i=0;i<4;i++)await slots.WaitAsync();}
            catch{}finally{cert.Dispose();cts.Dispose();slots.Dispose();}
        });
    }
}
