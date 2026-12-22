// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;

namespace OfficeLink.Core;

public record FileOffer(Guid Id, Guid Sender, Guid Recipient, string Name, long Bytes, string Sha256, long Created);
public record FileControl(Guid EventId, Guid TransferId, string Action, long At, long? SeenAt=null, FileOffer? Offer=null, string? Hash=null);
public record FilePending(Guid Peer, FileControl Control);
public record FileCommand(string Kind, FileControl? Control=null, Guid TransferId=default, long Offset=0);
public record FileReply(bool Ok,long Count=0,string? Error=null);
public record TransferItem(FileOffer Offer,bool Outgoing,string Status,long Updated,string? Source=null,long SourceModified=0,
    long? SeenAt=null,long? Deadline=null,string? Destination=null,bool OwnsPartial=false,string? Note=null);
public record TransferEvent(Guid Transfer,Guid Actor,string Action,long At,long Recorded,string? Detail);
public record TransferState(Guid Owner,List<TransferItem> Items,List<FilePending> Outbox,List<Guid> Processed,List<TransferEvent> Events);
public static class FileRules
{
    public const int Port=42078;
    public const long Segment=16L*1024*1024;
    public const long SeenTtl=24*60*60;
    public const long UnseenTtl=7*24*60*60;
    public static bool Terminal(string status)=>status is "Completed" or "Declined" or "Expired" or "Cancelled" or "Failed";
    public static long Expiry(TransferItem i)=>i.Deadline??i.Offer.Created+UnseenTtl;
    public static string Partial(TransferItem i)=>i.Destination+".officelink-"+i.Offer.Id.ToString("N")+".part";
    public static void Validate(FileOffer o,Guid sender,Guid recipient,long now)
    {
        if(o.Id==Guid.Empty||sender==recipient||o.Sender!=sender||o.Recipient!=recipient||
            string.IsNullOrWhiteSpace(o.Name)||o.Name.Length>255||o.Name is "." or ".."||
            o.Name.Any(c=>char.IsControl(c)||c is '/' or '\\' or ':' or '<' or '>' or '|' or '?' or '*' or '"')||
            o.Bytes<0||o.Created<0||o.Created>now+300||o.Sha256?.Length!=64||!o.Sha256.All(Uri.IsHexDigit))
            throw new FormatException("Invalid file offer.");
    }
    public static async Task<(long Bytes,string Hash,long Modified)> DescribeAsync(string source,CancellationToken ct)
    {
        using var stream=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan|FileOptions.Asynchronous);
        var size=stream.Length;
        var modified=File.GetLastWriteTimeUtc(source).Ticks;
        var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));
        return(size,hash,modified);
    }
}
public sealed class TransferStore:IDisposable
{
    private readonly object gate=new();
    private readonly string path;
    private readonly byte[] key,salt;
    private readonly Func<long> clock;
    private TransferState state;
    private bool disposed;
    public TransferStore(string path,Guid owner,string password,Func<long>? clock=null)
    {
        this.path=path;this.clock=clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var data=File.Exists(path)?File.ReadAllBytes(path):null;
        if(data!=null&&(data.Length<44||data.Length>80_000_000))throw new FormatException("Invalid transfer history.");
        salt=data==null?RandomNumberGenerator.GetBytes(16):data[..16];
        key=Rfc2898DeriveBytes.Pbkdf2(password,salt,600000,HashAlgorithmName.SHA256,32);
        try { state=data==null?new(owner,[],[],[],[]):Protocol.Decode<TransferState>(Protocol.Open(key,data[16..]));
            if(state.Owner!=owner)throw new CryptographicException("Incorrect transfer profile."); }
        catch{CryptographicOperations.ZeroMemory(key);throw;}
    }
    public TransferState Snapshot(){lock(gate){ObjectDisposedException.ThrowIf(disposed,this);return Protocol.Decode<TransferState>(Protocol.Encode(state));}}
    public TransferItem Get(Guid id){lock(gate){ObjectDisposedException.ThrowIf(disposed,this);return state.Items.First(x=>x.Offer.Id==id);}}
    private void Edit(Func<TransferState,bool> action)
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            var next=Protocol.Decode<TransferState>(Protocol.Encode(state));
            if(!action(next))return;
            var data=Protocol.Encode(next);
            if(data.Length>60_000_000)throw new IOException("Transfer history reached the preview metadata limit; no records were deleted.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{File.WriteAllBytes(tmp,[..salt,..Protocol.Seal(key,data)]);File.Move(tmp,path,true);state=next;}
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
    }
    private long Now=>clock();
    private void Log(TransferState s,TransferItem item,Guid actor,string action,long at,string? detail=null)=>
        s.Events.Add(new(item.Offer.Id,actor,action,at,Now,detail));
    private static void Replace(TransferState s,TransferItem old,TransferItem item){s.Items[s.Items.IndexOf(old)]=item;}
    private void Queue(TransferState s,TransferItem i,string action,long? seen=null,string? hash=null)
    {
        s.Outbox.Add(new(i.Outgoing?i.Offer.Recipient:i.Offer.Sender,new(Guid.NewGuid(),i.Offer.Id,action,Now,seen,action=="offer"?i.Offer:null,hash)));
    }
    public void Offer(string source,IEnumerable<Guid> recipients,long length,string hash,long modified)
    {
        source=Path.GetFullPath(source);
        var name=Path.GetFileName(source);
        var ids=recipients.Distinct().ToArray();
        if(ids.Length is <1 or >31)throw new ArgumentException("Select 1–31 recipients.");
        Edit(s=>{
            foreach(var peer in ids)
            {
                var o=new FileOffer(Guid.NewGuid(),s.Owner,peer,name,length,hash,Now);
                FileRules.Validate(o,s.Owner,peer,Now);
                var i=new TransferItem(o,true,"Queued",Now,source,modified);
                s.Items.Add(i);Queue(s,i,"offer");Log(s,i,s.Owner,"Sent / queued",Now);
            }
            return true;
        });
    }
    public bool Receive(Guid peer,FileControl control)
    {
        var fresh=false;
        Edit(s=>{
            if(control.EventId==Guid.Empty||control.TransferId==Guid.Empty||control.At<0||control.At>Now+300)throw new FormatException("Invalid file event.");
            if(s.Processed.Contains(control.EventId))return false;
            var i=s.Items.FirstOrDefault(x=>x.Offer.Id==control.TransferId);
            if(control.Action=="offer")
            {
                var offer=control.Offer??throw new FormatException("No offer.");
                FileRules.Validate(offer,peer,s.Owner,Now);
                if(offer.Id!=control.TransferId)throw new FormatException("Offer ID mismatch.");
                if(i==null)
                {
                    var status=Now>=offer.Created+FileRules.UnseenTtl?"Expired":"Offered";
                    i=new(offer,false,status,Now);
                    s.Items.Add(i);Log(s,i,peer,"Offer received",control.At);
                    if(status=="Expired"){Log(s,i,s.Owner,"Expired",Now);Queue(s,i,"expired");}
                    fresh=true;
                }
                else if(i.Offer!=offer||i.Outgoing)throw new CryptographicException("Conflicting offer.");
            }
            else
            {
                if(i==null||peer!=(i.Outgoing?i.Offer.Recipient:i.Offer.Sender))throw new CryptographicException("Incorrect transfer peer.");
                var old=i;
                if(i.Outgoing)
                {
                    if(control.Action is "seen" or "accepted")
                    {
                        var seen=control.SeenAt??throw new FormatException("Missing view timestamp.");
                        if(seen<i.Offer.Created-300||seen>Now+300||seen>control.At+300)throw new FormatException("Invalid view timestamp.");
                        if(!FileRules.Terminal(i.Status))
                        {
                            var viewed=i.SeenAt??Math.Min(seen,Now);
                            var deadline=viewed+FileRules.SeenTtl;
                            var target=Now>=deadline?"Expired":control.Action=="accepted"||i.Status=="Accepted"?"Accepted":"Seen";
                            i=i with { SeenAt=viewed,Deadline=deadline,Status=target,Updated=Now,Source=target=="Expired"?null:i.Source };
                            if(target=="Expired"){Queue(s,i,"cancelled");Log(s,i,s.Owner,"Expired",Now);}
                        }
                    }
                    else if(control.Action=="completed")
                    {
                        if(!string.Equals(control.Hash,i.Offer.Sha256,StringComparison.OrdinalIgnoreCase))
                            throw new CryptographicException("Incorrect completion hash.");
                        if(i.Status=="Accepted"||i.Status=="Completed"||i.Status=="Expired"&&i.Deadline!=null&&control.At<=i.Deadline)
                            i=i with{Status="Completed",Source=null,Updated=Now};
                        else throw new InvalidOperationException("Transfer not accepted.");
                    }
                    else if(control.Action is "declined" or "expired" or "failed")
                    {
                        if(!FileRules.Terminal(i.Status))i=i with{Status=control.Action=="declined"?"Declined":control.Action=="expired"?"Expired":"Failed",Source=null,Updated=Now};
                    }
                    else throw new FormatException("Invalid recipient event.");
                }
                else
                {
                    if(control.Action!="cancelled")throw new FormatException("Invalid sender event.");
                    if(!FileRules.Terminal(i.Status))i=i with{Status="Cancelled",Updated=Now};
                }
                Replace(s,old,i);
                Log(s,i,peer,control.Action=="completed"?"Recipient reported verified download":control.Action,control.At);
                if(old.Outgoing&&old.Source!=null&&i.Source==null)Log(s,i,s.Owner,"Source reference released (original retained)",Now);
            }
            s.Processed.Add(control.EventId);
            return true;
        });
        return fresh;
    }
    public void Confirm(FilePending pending)
    {
        Edit(s=>{
            if(s.Outbox.RemoveAll(x=>x.Control.EventId==pending.Control.EventId&&x.Peer==pending.Peer)==0)return false;
            var i=s.Items.First(x=>x.Offer.Id==pending.Control.TransferId);
            if(pending.Control.Action=="offer")
            {
                if(i.Status=="Queued")Replace(s,i,i with{Status="Offered",Updated=Now});
                Log(s,i,pending.Peer,"Offer delivered",Now,"Authenticated acknowledgement received");
            }
            return true;
        });
    }
    public void View(Guid id)
    {
        Edit(s=>{
            var i=s.Items.First(x=>x.Offer.Id==id);
            if(i.Outgoing||i.SeenAt!=null||FileRules.Terminal(i.Status))return false;
            if(Now>=FileRules.Expiry(i)){ExpireOne(s,i);return true;}
            var next=i with{Status="Seen",SeenAt=Now,Deadline=Now+FileRules.SeenTtl,Updated=Now};
            Replace(s,i,next);Queue(s,next,"seen",next.SeenAt);Log(s,next,s.Owner,"Seen",Now);return true;
        });
    }
    public void Accept(Guid id,string destination)
    {
        destination=Path.GetFullPath(destination);
        Edit(s=>{
            var i=s.Items.First(x=>x.Offer.Id==id);
            if(i.Outgoing||i.Status!="Seen"||Now>=FileRules.Expiry(i))throw new InvalidOperationException("Offer unavailable; open the offer first.");
            if(File.Exists(destination)||Directory.Exists(destination))throw new IOException("Choose a new file name; existing files are never overwritten.");
            var next=i with{Status="Accepted",Destination=destination,Updated=Now};
            if(File.Exists(FileRules.Partial(next))||Directory.Exists(FileRules.Partial(next)))throw new IOException("Staging path already exists.");
            Replace(s,i,next);Queue(s,next,"accepted",next.SeenAt);Log(s,next,s.Owner,"Accepted",Now);return true;
        });
    }
    public void Cancel(Guid id)
    {
        Edit(s=>{
            var i=s.Items.First(x=>x.Offer.Id==id);
            if(FileRules.Terminal(i.Status))return false;
            var next=i with{Status=i.Outgoing?"Cancelled":"Declined",Source=null,Updated=Now};
            // Keep offer control first if already queued so a late arriving cancellation can be recognized.
            Replace(s,i,next);Queue(s,next,i.Outgoing?"cancelled":"declined");
            Log(s,next,s.Owner,next.Status,Now);
            if(i.Outgoing)Log(s,next,s.Owner,"Source reference released (original retained)",Now);
            return true;
        });
    }
    private void ExpireOne(TransferState s,TransferItem i)
    {
        var n=i with{Status="Expired",Source=null,Updated=Now};
        Replace(s,i,n);Queue(s,n,i.Outgoing?"cancelled":"expired");Log(s,n,s.Owner,"Expired",Now);
        if(i.Outgoing)Log(s,n,s.Owner,"Source reference released (original retained)",Now);
    }
    public void Expire()
    {
        Edit(s=>{
            var expired=s.Items.Where(i=>!FileRules.Terminal(i.Status)&&Now>=FileRules.Expiry(i)).ToArray();
            foreach(var i in expired)ExpireOne(s,i);
            return expired.Length>0;
        });
    }
    // Only the download worker calls this method, immediately after creating a fresh app-owned partial.
    public void OwnPartial(Guid id)
    {
        Edit(s=>{
            var i=s.Items.First(x=>x.Offer.Id==id);
            if(i.Outgoing||i.Destination==null||i.Status!="Accepted"||Now>=FileRules.Expiry(i))throw new InvalidOperationException("Transfer is not active.");
            if(i.OwnsPartial)return false;
            Replace(s,i,i with{OwnsPartial=true});Log(s,i,s.Owner,"Partial created",Now);return true;
        });
    }
    public bool Active(Guid id)
    {
        var i=Get(id);
        return i.Status=="Accepted"&&Now<FileRules.Expiry(i);
    }
    public void Complete(Guid id,string hash)
    {
        // Called only after file length/hash verification; rename and persist while holding store gate,
        // preventing a concurrent decline or expiry from winning between checks and rename.
        Edit(s=>{
            var i=s.Items.First(x=>x.Offer.Id==id);
            if(i.Outgoing||i.Destination==null||!i.OwnsPartial||i.Status!="Accepted"||Now>=FileRules.Expiry(i)||
                !string.Equals(hash,i.Offer.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Cannot finalize unverified or expired transfer.");
            var part=FileRules.Partial(i);
            if(File.Exists(part))
            {
                if(new FileInfo(part).Length!=i.Offer.Bytes)throw new IOException("Incorrect partial length.");
                File.Move(part,i.Destination,false);
            }
            else throw new IOException("Partial missing; verify the selected destination manually.");
            var n=i with{Status="Completed",OwnsPartial=false,Updated=Now};Replace(s,i,n);
            Queue(s,n,"completed",hash:hash);
            Log(s,n,s.Owner,"Downloaded and SHA-256 verified",Now);Log(s,n,s.Owner,"Partial promoted to destination (not deleted)",Now);return true;
        });
    }
    public void Fail(Guid id,string reason)
    {
        Edit(s=>{
            var i=s.Items.First(x=>x.Offer.Id==id);
            if(FileRules.Terminal(i.Status))return false;
            var n=i with{Status="Failed",Source=null,Updated=Now,Note=reason};Replace(s,i,n);
            Queue(s,n,i.Outgoing?"cancelled":"failed");Log(s,n,s.Owner,"Failed",Now,reason);
            if(i.Outgoing)Log(s,n,s.Owner,"Source reference released (original retained)",Now);
            return true;
        });
    }
    public void Cleanup()
    {
        // Deliberately called only by the single download worker, never in parallel with a download.
        Edit(s=>{
            var done=s.Items.Where(i=>!i.Outgoing&&i.OwnsPartial&&i.Destination!=null&&FileRules.Terminal(i.Status)).ToArray();
            var changed=false;
            foreach(var i in done)
            {
                var part=FileRules.Partial(i);
                try
                {
                    if(File.Exists(part))
                    {
                        if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)continue;
                        File.Delete(part);Log(s,i,s.Owner,"Managed partial deleted",Now);
                    }
                    else Log(s,i,s.Owner,"Managed partial absent",Now);
                    Replace(s,i,i with{OwnsPartial=false});changed=true;
                }
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
            return changed;
        });
    }
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;CryptographicOperations.ZeroMemory(key);}}
}
