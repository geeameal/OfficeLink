// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
namespace OfficeLink.Core;

public record Contact(Guid Id, string Name, long LastSeen);
public record Receipt(Guid MessageId, Guid Recipient, long? Delivered, long? Seen);
public record ChatState(Guid Owner, List<Contact> Contacts, List<ChatMessage> Messages,
    List<Frame> Outbox, List<Receipt> Receipts, List<Guid> Read);
public sealed class ChatStore : IDisposable
{
    private readonly object gate = new();
    private readonly string path;
    private readonly byte[] key, salt;
    private ChatState state;
    private bool disposed;
    public ChatStore(string path, Guid owner, string password)
    {
        this.path = path;
        var bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (bytes != null && (bytes.Length < 44 || bytes.Length > 80_000_000)) throw new FormatException("Invalid conversation history");
        salt = bytes == null ? RandomNumberGenerator.GetBytes(16) : bytes[..16];
        key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 600000, HashAlgorithmName.SHA256, 32);
        try
        {
            state = bytes == null ? new(owner, [], [], [], [], []) :
                Protocol.Decode<ChatState>(Protocol.Open(key, bytes[16..]));
            if (state.Owner != owner) throw new CryptographicException("History belongs to a different account");
        }
        catch { CryptographicOperations.ZeroMemory(key); throw; }
    }
    private void Ensure() { ObjectDisposedException.ThrowIf(disposed, this); }
    public ChatState Snapshot()
    {
        lock(gate) { Ensure(); return Protocol.Decode<ChatState>(Protocol.Encode(state)); }
    }
    private void Change(Func<ChatState,bool> action)
    {
        lock(gate)
        {
            Ensure();
            var next = Protocol.Decode<ChatState>(Protocol.Encode(state));
            if (!action(next)) return;
            var plain = Protocol.Encode(next);
            if (plain.Length > 60_000_000) throw new IOException("Preview history limit reached. Preserve or export the history before continuing.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temp, [..salt, ..Protocol.Seal(key, plain)]); File.Move(temp,path,true); state = next; }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
    private static void Upsert(ChatState s, Guid id, string name, long t)
    {
        var old = s.Contacts.Find(x => x.Id == id);
        if (old != null) s.Contacts.Remove(old);
        s.Contacts.Add(new(id,name,Math.Max(old?.LastSeen ?? 0,t)));
    }
    public void Observe(IEnumerable<Peer> peers)
    {
        var incoming = peers.ToArray();
        if (incoming.Length == 0) return;
        Change(s =>
        {
            var changed = false;
            foreach (var p in incoming)
            {
                if (p.Id == s.Owner) continue;
                var old = s.Contacts.Find(x => x.Id == p.Id);
                // Persist last-seen at most once a minute rather than continually
                // rewriting history for each discovery packet.
                if (old == null || old.Name != p.Name || p.Seen.ToUnixTimeSeconds() >= old.LastSeen + 60)
                { Upsert(s,p.Id,p.Name,p.Seen.ToUnixTimeSeconds()); changed = true; }
            }
            return changed;
        });
    }
    public void Queue(IEnumerable<Guid> members, string text)
    {
        var roster = ChatProtocol.Roster(members);
        text = text.Trim();
        if (text.Length is < 1 or > 4000) throw new FormatException("Enter 1–4000 characters.");
        Change(s =>
        {
            if (!roster.Contains(s.Owner) || roster.Any(id => id != s.Owner && !s.Contacts.Any(c=>c.Id==id) && !s.Messages.Any(m=>m.Members.Contains(id))))
                throw new InvalidOperationException("Only previously discovered approved colleagues may be selected.");
            var message = new ChatMessage(Guid.NewGuid(), s.Owner, roster, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), text);
            s.Messages.Add(message);
            foreach (var id in roster.Where(i=>i!=s.Owner))
            {
                s.Outbox.Add(new(message.Id,"message",s.Owner,id,message,null));
                s.Receipts.Add(new(message.Id,id,null,null));
            }
            return true;
        });
    }
    public bool Receive(Member sender, Frame frame)
    {
        var fresh = false;
        Change(s =>
        {
            ChatProtocol.Validate(frame,sender.Id,s.Owner);
            if (frame.Kind == "message")
            {
                var m = frame.Message!;
                var old = s.Messages.FirstOrDefault(x=>x.Id==m.Id);
                if (old != null)
                {
                    if (old.Sender != m.Sender || old.Text != m.Text || old.Sent != m.Sent || !old.Members.SequenceEqual(m.Members))
                        throw new CryptographicException("Conflicting message ID");
                    return false;
                }
                s.Messages.Add(m);
                Upsert(s,sender.Id,sender.Name,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                fresh = true;
                return true;
            }
            var receipt = s.Receipts.FirstOrDefault(r=>r.MessageId==frame.SeenId && r.Recipient==sender.Id);
            if (receipt == null) throw new CryptographicException("Receipt does not match a sent message");
            if (receipt.Seen != null) return false;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            s.Receipts.Remove(receipt);
            s.Receipts.Add(receipt with { Delivered = receipt.Delivered ?? now, Seen = now });
            return true;
        });
        return fresh;
    }
    public void Confirm(Frame frame)
    {
        Change(s =>
        {
            var removed = s.Outbox.RemoveAll(x=>x.Id==frame.Id && x.To==frame.To && x.Kind==frame.Kind);
            if (removed == 0) return false;
            if(frame.Kind=="message")
            {
                var r = s.Receipts.Find(x=>x.MessageId==frame.Id && x.Recipient==frame.To);
                if(r!=null && r.Delivered==null)
                { s.Receipts.Remove(r); s.Receipts.Add(r with {Delivered=DateTimeOffset.UtcNow.ToUnixTimeSeconds()}); }
            }
            return true;
        });
    }
    public void MarkRead(string conversation)
    {
        Change(s =>
        {
            var unseen = s.Messages.Where(m=>m.Sender!=s.Owner && ChatProtocol.Conversation(m.Members)==conversation && !s.Read.Contains(m.Id)).ToArray();
            foreach (var m in unseen)
            {
                s.Read.Add(m.Id);
                s.Outbox.Add(new(Guid.NewGuid(),"seen",s.Owner,m.Sender,null,m.Id));
            }
            return unseen.Length>0;
        });
    }
    public void Dispose() { lock(gate) { if(disposed)return; disposed=true; CryptographicOperations.ZeroMemory(key); } }
}
