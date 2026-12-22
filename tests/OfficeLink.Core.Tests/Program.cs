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

var transferDir=Path.Combine(Path.GetTempPath(),"OfficeLink-file-tests-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(transferDir);
try
{
    var source=Path.Combine(transferDir,"original.bin");
    // More than one segment proves that the worker resumes at the existing partial length.
    var original=RandomNumberGenerator.GetBytes((int)FileRules.Segment+137);
    File.WriteAllBytes(source,original);
    var meta=await FileRules.DescribeAsync(source,CancellationToken.None);
    long fake=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var aPath=Path.Combine(transferDir,"sender.vault");
    var mPath=Path.Combine(transferDir,"recipient.vault");
    using var senderStore=new TransferStore(aPath,adminId,"test-only-passphrase",()=>fake);
    using var receiverStore=new TransferStore(mPath,memberId,"test-only-passphrase",()=>fake);
    using var aCert=ChatProtocol.CreateTlsCertificate(admin);
    using var mCert=ChatProtocol.CreateTlsCertificate(member);
    using var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
    listener.Start();var port=((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    async Task Exchange(Profile clientProfile,System.Security.Cryptography.X509Certificates.X509Certificate2 clientCert,
        Profile hostProfile,System.Security.Cryptography.X509Certificates.X509Certificate2 hostCert,
        TransferStore hostStore,Func<CancellationToken,Task> action)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var server=Task.Run(async()=>{
            using var tcp=await listener.AcceptTcpClientAsync(timeout.Token);
            await FileTransport.ReceiveAsync(hostProfile,hostCert,tcp,hostStore,null,timeout.Token);
        });
        await Task.WhenAll(server,action(timeout.Token));
    }
    senderStore.Offer(source,[memberId,thirdId],meta.Bytes,meta.Hash,meta.Modified);
    var offered=senderStore.Snapshot().Items.Single(i=>i.Offer.Recipient==memberId);
    var offer=senderStore.Snapshot().Outbox.Single(p=>p.Peer==memberId);
    Assert(senderStore.Snapshot().Items.Count==2,"Group file offers are recipient-specific");
    await Exchange(admin,aCert,member,mCert,receiverStore,ct=>FileTransport.ControlAsync(admin,aCert,System.Net.IPAddress.Loopback,port,offer,ct));
    senderStore.Confirm(offer);
    Assert(receiverStore.Get(offered.Offer.Id).Status=="Offered","Metadata delivered over authenticated TLS");
    Assert(!receiverStore.Receive(adminId,offer.Control),"Duplicate file event deduplicated");
    Assert(receiverStore.Get(offered.Offer.Id).Deadline==null,"Unseen offer has no 24-hour deadline");
    fake+=120;
    receiverStore.View(offered.Offer.Id);
    Assert(receiverStore.Get(offered.Offer.Id).Deadline==fake+FileRules.SeenTtl,"Viewing begins 24-hour deadline");
    var seenEvent=receiverStore.Snapshot().Outbox.Single();
    Reject(()=>senderStore.Receive(thirdId,seenEvent.Control),"Unauthorized peer cannot control another recipient's transfer");
    await Exchange(member,mCert,admin,aCert,senderStore,ct=>FileTransport.ControlAsync(member,mCert,System.Net.IPAddress.Loopback,port,seenEvent,ct));
    receiverStore.Confirm(seenEvent);
    var destination=Path.Combine(transferDir,"received.bin");
    File.WriteAllText(destination,"existing");
    try{receiverStore.Accept(offered.Offer.Id,destination);throw new Exception("FAILED: existing file overwritten");}catch(IOException){}
    Assert(File.ReadAllText(destination)=="existing","Existing destination protected");
    File.Delete(destination);
    receiverStore.Accept(offered.Offer.Id,destination);
    var accepted=receiverStore.Snapshot().Outbox.Single();
    await Exchange(member,mCert,admin,aCert,senderStore,ct=>FileTransport.ControlAsync(member,mCert,System.Net.IPAddress.Loopback,port,accepted,ct));
    receiverStore.Confirm(accepted);
    await Exchange(member,mCert,admin,aCert,senderStore,ct=>FileTransport.PullAsync(member,mCert,System.Net.IPAddress.Loopback,port,receiverStore,receiverStore.Get(offered.Offer.Id),ct));
    var partial=FileRules.Partial(receiverStore.Get(offered.Offer.Id));
    Assert(File.Exists(partial)&&new FileInfo(partial).Length==FileRules.Segment&&!File.Exists(destination),"First segment staged, no completed file before verification");
    // Reopen the encrypted store while a partial exists; resume uses the durable offset.
    using(var reopened=new TransferStore(mPath,memberId,"test-only-passphrase",()=>fake))
    {
        Assert(reopened.Get(offered.Offer.Id).OwnsPartial,"Partial ownership persists");
    }
    await Exchange(member,mCert,admin,aCert,senderStore,ct=>FileTransport.PullAsync(member,mCert,System.Net.IPAddress.Loopback,port,receiverStore,receiverStore.Get(offered.Offer.Id),ct));
    Assert(File.Exists(destination)&&File.ReadAllBytes(destination).SequenceEqual(original)&&!File.Exists(partial),"Resumed segment verified and promoted without overwrite");
    var completed=receiverStore.Snapshot().Outbox.Single();
    await Exchange(member,mCert,admin,aCert,senderStore,ct=>FileTransport.ControlAsync(member,mCert,System.Net.IPAddress.Loopback,port,completed,ct));
    receiverStore.Confirm(completed);
    Assert(senderStore.Get(offered.Offer.Id).Status=="Completed"&&senderStore.Get(offered.Offer.Id).Source==null,"Sender releases source reference after verified receipt");
    Assert(File.Exists(source)&&File.Exists(destination),"Original and complete recipient file preserved");
    // A distinct accepted attachment expires with an owned incomplete file.
    senderStore.Offer(source,[memberId],meta.Bytes,meta.Hash,meta.Modified);
    var extra=senderStore.Snapshot().Outbox.Last(p=>p.Peer==memberId);
    receiverStore.Receive(adminId,extra.Control);
    receiverStore.View(extra.Control.TransferId);
    var expPath=Path.Combine(transferDir,"expired.bin");
    receiverStore.Accept(extra.Control.TransferId,expPath);
    var exp=receiverStore.Get(extra.Control.TransferId);
    var expPart=FileRules.Partial(exp);
    File.WriteAllText(expPart,"partial");receiverStore.OwnPartial(exp.Offer.Id);
    fake+=FileRules.SeenTtl+1;
    receiverStore.Expire();receiverStore.Cleanup();
    Assert(receiverStore.Get(exp.Offer.Id).Status=="Expired"&&!File.Exists(expPart),"Expired managed partial cleaned");
    Assert(receiverStore.Snapshot().Events.Any(x=>x.Transfer==exp.Offer.Id&&x.Action=="Managed partial deleted"),"Cleanup audit retained");
    Assert(File.Exists(source)&&File.Exists(destination),"Expiry does not delete original or completed download");
    var declinedOffer=senderStore.Snapshot().Outbox.First(p=>p.Peer==thirdId);
    using(var thirdStore=new TransferStore(Path.Combine(transferDir,"third.vault"),thirdId,"test-only-passphrase",()=>fake))
    {
        thirdStore.Receive(adminId,declinedOffer.Control);
        thirdStore.Cancel(declinedOffer.Control.TransferId);
        var decline=thirdStore.Snapshot().Outbox.Last();
        senderStore.Receive(thirdId,decline.Control);
        Assert(senderStore.Get(decline.Control.TransferId).Status=="Declined","Recipient decline clears only own offer");
    }
    fake+=FileRules.UnseenTtl;
    senderStore.Expire();
    Assert(senderStore.Snapshot().Items.All(i=>FileRules.Terminal(i.Status))&&File.Exists(source),"Unseen offers expire without deleting originals");
    using var restored=new TransferStore(aPath,adminId,"test-only-passphrase",()=>fake);
    Assert(restored.Snapshot().Events.Any(e=>e.Action=="Recipient reported verified download"),"Audit history survives restart");
}
finally{Directory.Delete(transferDir,true);}

var sharedDir=Path.Combine(Path.GetTempPath(),"OfficeLink-shares-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sharedDir);
try
{
    var folder=Path.Combine(sharedDir,"originals");Directory.CreateDirectory(folder);
    var nested=Path.Combine(folder,"Reports");Directory.CreateDirectory(nested);
    var original=Path.Combine(nested,"sample.bin");
    var data=RandomNumberGenerator.GetBytes(1024*1024+13);File.WriteAllBytes(original,data);
    var vault=Path.Combine(sharedDir,"shares.vault");
    using var shares=new ShareStore(vault,adminId,"test-only-passphrase");
    var share=shares.Create("Reports",folder,[memberId],false);
    Assert(shares.Catalog(memberId,0,out _).Single().Id==share,"Authorized shared folder catalog");
    Assert(shares.Catalog(thirdId,0,out _).Length==0,"Hidden folder from unselected office member");
    Assert(!shares.CanRead(share,thirdId),"Unauthorized direct request blocked");
    var sh=shares.Authorize(share,memberId);
    Assert(ShareRules.List(sh,[],0,out _).Single().Directory,"Directory contents visible");
    Assert(ShareRules.Resolve(sh,["Reports","sample.bin"],false)==original,"Nested file resolution");
    foreach(var invalid in new[]{"..",".","C:","CON.txt","a/b","a\\b","file."})
        Assert(!ShareRules.ValidPart(invalid),"Reject unsafe path segment "+invalid);
    try{ShareRules.Resolve(sh,[".."],true);throw new Exception("Traversal accepted");}catch(UnauthorizedAccessException){Assert(true,"Path traversal rejected");}
    using var hostCert=ChatProtocol.CreateTlsCertificate(admin);
    using var memberCert=ChatProtocol.CreateTlsCertificate(member);
    using var thirdCert=ChatProtocol.CreateTlsCertificate(third);
    var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
    listener.Start();
    try
    {
        int port=((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct=timeout.Token;
        async Task Serve()
        {
            using var tcp=await listener.AcceptTcpClientAsync(ct);
            await SharedFolderTransport.ReceiveAsync(admin,hostCert,tcp,shares,ct);
        }
        async Task<ShareReply> Query(Profile who,System.Security.Cryptography.X509Certificates.X509Certificate2 cert,ShareRequest cmd)
        {
            var server=Serve();
            try{return await SharedFolderTransport.QueryAsync(who,cert,System.Net.IPAddress.Loopback,port,adminId,cmd,ct);}
            finally{await server;}
        }
        var catalog=await Query(member,memberCert,new("catalog"));
        Assert(catalog.Shares!.Single().Id==share,"TLS shared folder catalog");
        var deniedCatalog=await Query(third,thirdCert,new("catalog"));
        Assert(deniedCatalog.Shares!.Length==0,"TLS non-ACL catalog hidden");
        try{await Query(third,thirdCert,new("list",share,[]));throw new Exception("Unauthorized listing accepted");}
        catch(IOException){Assert(true,"TLS unauthorized direct listing denied");}
        var listing=await Query(member,memberCert,new("list",share,["Reports"]));
        Assert(listing.Entries!.Single().Bytes==data.Length,"TLS nested file list");
        try{await Query(member,memberCert,new("list",share,[".."]));throw new Exception("Traversal accepted over TLS");}
        catch(IOException){Assert(true,"TLS traversal blocked");}
        var destination=Path.Combine(sharedDir,"received.bin");
        var worker=Serve();
        await SharedFolderTransport.DownloadAsync(member,memberCert,System.Net.IPAddress.Loopback,port,adminId,share,["Reports","sample.bin"],destination,ct);
        await worker;
        Assert(File.ReadAllBytes(destination).SequenceEqual(data),"Direct TLS shared-folder download verified");
        Assert(shares.Snapshot().Events.Any(x=>x.Actor==memberId&&x.Action=="Recipient reported verified download"),"Authenticated recipient receipt logged");
        try{await SharedFolderTransport.DownloadAsync(member,memberCert,System.Net.IPAddress.Loopback,port,adminId,share,["Reports","sample.bin"],destination,ct);throw new Exception("Overwrite allowed");}
        catch(IOException){Assert(true,"Existing destination protected");}
        shares.Update(share,"Reports",[thirdId],false);
        Assert(!shares.CanRead(share,memberId)&&shares.CanRead(share,thirdId),"Permission changes applied");
        shares.Stop(share);
        Assert(!shares.CanRead(share,thirdId)&&File.Exists(original)&&File.Exists(destination),"Stop sharing preserves original and downloaded copy");
        using var reopened=new ShareStore(vault,adminId,"test-only-passphrase");
        Assert(reopened.Snapshot().Events.Any(x=>x.Action=="Sharing stopped (originals retained)"),"Encrypted share audit persists");
    }
    finally{listener.Stop();}
}
finally{Directory.Delete(sharedDir,true);}
