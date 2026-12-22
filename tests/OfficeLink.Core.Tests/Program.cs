// SPDX-License-Identifier: MPL-2.0
using OfficeLink.Core;
using System.Security.Cryptography;

static void Assert(bool result, string name)
{
    if (!result) throw new Exception("FAILED: " + name);
    Console.WriteLine("PASS: " + name);
}
static void Reject(Action action, string name)
{
    try { action(); } catch (Exception e) when (e is CryptographicException or FormatException or System.Text.Json.JsonException) { Console.WriteLine("PASS: " + name); return; }
    throw new Exception("FAILED, accepted: " + name);
}
var admin = Protocol.CreateOffice("Test Office", "Administrator");
var request = Protocol.NewRequest("Member");
var approval = Protocol.Approve(admin, Protocol.GetRequest(request));
var member = Protocol.Accept(request, approval);
var stranger = Protocol.CreateOffice("Other", "Stranger");
var now = DateTimeOffset.UtcNow;
var packet = Protocol.Announce(member, now);
Assert(Protocol.Receive(admin, packet, now).Name == "Member", "Authorized discovery");
Reject(() => Protocol.Receive(stranger, packet, now), "Different office key");
var bad = (byte[])packet.Clone(); bad[^1] ^= 1;
Reject(() => Protocol.Receive(admin, bad, now), "Modified packet");
Reject(() => Protocol.Receive(admin, packet, now.AddSeconds(40)), "Stale presence");
Reject(() => Protocol.Accept(Protocol.NewRequest("Member"), approval), "Approval bound to member key");
var forged = member with { PrivateKey = stranger.PrivateKey };
Reject(() => Protocol.Receive(admin, Protocol.Announce(forged, now), now), "Wrong signing key");
var wrongRoot = stranger with { Membership = stranger.Membership! with { DiscoveryKey = approval.DiscoveryKey } };
Reject(() => Protocol.Receive(admin, Protocol.Announce(wrongRoot, now), now), "Wrong root despite known group key");
var locked = Vault.Lock(member, "test-only-passphrase");
Assert(Vault.Unlock(locked, "test-only-passphrase").Name == "Member", "Encrypted profile round-trip");
Reject(() => Vault.Unlock(locked, "incorrect-password"), "Wrong local passphrase");

var adminId=Protocol.ReadMember(admin.Membership!).Id;
var memberId=Protocol.ReadMember(member.Membership!).Id;
var thirdReq=Protocol.NewRequest("Third");
var third=Protocol.Accept(thirdReq,Protocol.Approve(admin,Protocol.GetRequest(thirdReq)));
var thirdId=Protocol.ReadMember(third.Membership!).Id;
var rootDir=Path.Combine(Path.GetTempPath(),"OfficeLink-tests-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(rootDir);
try
{
    var aPath=Path.Combine(rootDir,"a.olprofile");
    var mPath=Path.Combine(rootDir,"m.olprofile");
    using(var aStore=new ChatStore(aPath,adminId,"test-only-passphrase"))
    using(var mStore=new ChatStore(mPath,memberId,"test-only-passphrase"))
    {
        aStore.Observe([new Peer(memberId,"Member",now),new Peer(thirdId,"Third",now)]);
        aStore.Queue([adminId,memberId],"Hello, approved colleague");
        var messageFrame=aStore.Snapshot().Outbox.Single();
        Assert(messageFrame.Kind=="message" && messageFrame.To==memberId,"Private message queued");
        Reject(()=>ChatProtocol.Validate(messageFrame,thirdId,memberId),"Forged frame sender");
        Reject(()=>ChatProtocol.Validate(messageFrame,adminId,thirdId),"Wrong recipient");
        using var aCert=ChatProtocol.CreateTlsCertificate(admin);
        using var mCert=ChatProtocol.CreateTlsCertificate(member);
        using var otherCert=ChatProtocol.CreateTlsCertificate(stranger);
        Assert(ChatProtocol.Authenticate(admin,mCert,memberId).Id==memberId,"TLS key bound to member");
        Reject(()=>ChatProtocol.Authenticate(admin,mCert,thirdId),"Wrong TLS peer identity");
        Reject(()=>ChatProtocol.Authenticate(admin,otherCert),"Wrong-office TLS certificate");
        using var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        listener.Start();
        var port=((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var server=Task.Run(async ()=>{
            using var socket=await listener.AcceptTcpClientAsync(cts.Token);
            await PeerTransport.ReceiveAsync(member,mCert,socket,mStore.Receive,null,cts.Token);
        });
        await Task.WhenAll(server,PeerTransport.SendAsync(admin,aCert,System.Net.IPAddress.Loopback,port,messageFrame,cts.Token));
        Assert(mStore.Snapshot().Messages.Count==1,"Mutually authenticated TCP/TLS delivery");
        Assert(!mStore.Receive(Protocol.ReadMember(admin.Membership!),messageFrame),"Duplicate frame deduplication");
        aStore.Confirm(messageFrame);
        Assert(aStore.Snapshot().Outbox.Count==0 && aStore.Snapshot().Receipts.Single().Delivered != null,"Acknowledged durable delivery");
        mStore.MarkRead(ChatProtocol.Conversation(messageFrame.Message!.Members));
        var seen=mStore.Snapshot().Outbox.Single();
        aStore.Receive(Protocol.ReadMember(member.Membership!),seen); mStore.Confirm(seen);
        Assert(aStore.Snapshot().Receipts.Single().Seen!=null,"Recipient-specific seen receipt");
        aStore.Queue([adminId,memberId,thirdId],"Group test");
        Assert(aStore.Snapshot().Outbox.Count==2,"Group queues separate recipient transmissions");
    }
    using var restored=new ChatStore(aPath,adminId,"test-only-passphrase");
    Assert(restored.Snapshot().Messages.Count==2 && restored.Snapshot().Outbox.Count==2,"Offline outbox survives restart");
    Reject(()=>{using var wrong=new ChatStore(aPath,adminId,"wrong-passphrase");},"Chat vault rejects wrong password");
}
finally { Directory.Delete(rootDir,true); }
