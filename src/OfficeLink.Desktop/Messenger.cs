// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using OfficeLink.Core;

namespace OfficeLink.Desktop;
internal sealed class Messenger : IDisposable
{
    private readonly CancellationTokenSource cts = new();
    private readonly TcpListener listener = new(IPAddress.Any,ChatProtocol.Port);
    private readonly SemaphoreSlim slots = new(8);
    private readonly X509Certificate2 cert;
    private readonly Profile profile;
    private readonly ChatStore store;
    private readonly Func<List<Peer>> peers;
    private readonly Action<Member,Frame> onNew;
    private readonly Task listenerTask;
    private readonly Task senderTask;
    public string? Error { get; private set; }
    public Messenger(Profile p, ChatStore s, Func<List<Peer>> discovered, Action<Member,Frame> notify)
    {
        profile=p; store=s; peers=discovered; onNew=notify;
        cert=ChatProtocol.CreateTlsCertificate(p);
        try { listener.Start(); }
        catch { cert.Dispose(); throw; }
        listenerTask=Task.Run(()=>Listen(cts.Token));
        senderTask=Task.Run(()=>Send(cts.Token));
    }
    private async Task Listen(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client=await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if(!ct.IsCancellationRequested) Error="TCP listener stopped."; break; }
            if(!slots.Wait(0)) { client.Dispose(); continue; }
            _=Task.Run(async () =>
            {
                try
                {
                    using(client)
                    using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(12));
                        await PeerTransport.ReceiveAsync(profile,cert,client,store.Receive,onNew,timeout.Token);
                    }
                }
                catch { /* No acknowledgement for unauthenticated or unpersisted frames. */ }
                finally { slots.Release(); }
            });
        }
    }
    private async Task Send(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            try
            {
                var available=peers().Where(p=>p.Address!=null).ToDictionary(p=>p.Id);
                var failed=new HashSet<Guid>();
                foreach(var frame in store.Snapshot().Outbox.Where(f=>available.ContainsKey(f.To)).Take(32))
                {
                    if(ct.IsCancellationRequested) break;
                    if(!failed.Add(frame.To)) continue; // one queued item per peer per loop
                    if(!IPAddress.TryParse(available[frame.To].Address,out var address)) continue;
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(6));
                    try { await PeerTransport.SendAsync(profile,cert,address,ChatProtocol.Port,frame,timeout.Token); store.Confirm(frame); Error=null; }
                    catch (Exception) when (!ct.IsCancellationRequested) { Error="Some messages are waiting for a reachable approved peer."; }
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { Error="Message queue unavailable. Check local storage."; }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            try { await Task.Delay(1500,ct); } catch(OperationCanceledException) { break; }
        }
    }
    public void Dispose()
    {
        cts.Cancel(); listener.Stop();
        // Active TLS workers are cancelled; release the certificate only after
        // both loops and bounded accepted connections have drained.
        _=Task.Run(async () =>
        {
            try { await Task.WhenAll(listenerTask,senderTask); for(int i=0;i<8;i++) await slots.WaitAsync(); }
            catch { }
            finally { cert.Dispose(); cts.Dispose(); slots.Dispose(); }
        });
    }
}
