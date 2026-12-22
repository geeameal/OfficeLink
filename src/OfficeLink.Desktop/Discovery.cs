// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using OfficeLink.Core;
namespace OfficeLink.Desktop;

internal sealed class Discovery : IDisposable
{
    private readonly UdpClient socket;
    private readonly CancellationTokenSource cts = new();
    private readonly Profile profile;
    private readonly Guid own;
    private readonly ConcurrentDictionary<Guid, Peer> peers = new();
    public string? Error { get; private set; }
    public Discovery(Profile p)
    {
        profile = p;
        own = Protocol.ReadMember(p.Membership!).Id;
        socket = new UdpClient(new IPEndPoint(IPAddress.Any, 42076));
        socket.EnableBroadcast = true;
        _ = Task.Run(() => SendLoop(cts.Token));
        _ = Task.Run(() => ReceiveLoop(cts.Token));
    }
    private async Task SendLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var data = Protocol.Announce(profile, DateTimeOffset.UtcNow);
                await socket.SendAsync(data, new IPEndPoint(IPAddress.Broadcast, 42076), ct);
                Error = null;
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception e) { Error = "Broadcast failed: " + e.Message; }
            try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { break; }
        }
    }
    private async Task ReceiveLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult packet;
            try { packet = await socket.ReceiveAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (!ct.IsCancellationRequested) Error = "Network receive failed."; break; }
            try
            {
                var peer = Protocol.Receive(profile, packet.Buffer, DateTimeOffset.UtcNow) with { Address = packet.RemoteEndPoint.Address.ToString() };
                if (peer.Id != own)
                    peers.AddOrUpdate(peer.Id, peer, (_, old) => old.Seen >= peer.Seen ? old : peer);
            }
            catch (Exception) { /* Drop untrusted or malformed discovery traffic. */ }
        }
    }
    public List<Peer> Snapshot()
    {
        var cut = DateTimeOffset.UtcNow.AddSeconds(-15);
        return peers.Values.Where(p => p.Seen >= cut).OrderBy(p => p.Name).ToList();
    }
    public void Dispose()
    {
        cts.Cancel();
        socket.Dispose();
        // The loops observe cancellation; do not dispose their token source mid-await.
    }
}
