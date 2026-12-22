// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;

namespace OfficeLink.Core;

public record FolderShare(Guid Id,string Label,string Root,Guid[] Allowed,bool AllApproved,bool Enabled);
public record ShareInfo(Guid Id,string Label);
public record SharedEntry(string Name,bool Directory,long Bytes,long Modified);
public record ShareRequest(string Action,Guid ShareId=default,string[]? Parts=null,int Offset=0);
public record ShareReply(bool Ok,string? Error=null,ShareInfo[]? Shares=null,SharedEntry[]? Entries=null,bool More=false,long Bytes=0,string? Hash=null);
public record ShareReceipt(string Hash);
public record ShareEvent(Guid Share,Guid Actor,string Action,string Relative,long Bytes,long At);
public record ShareState(Guid Owner,List<FolderShare> Shares,List<ShareEvent> Events);

public static class ShareRules
{
    public const int Port=42079;
    public const int PageSize=24;
    public static bool ValidPart(string part)
    {
        if(string.IsNullOrWhiteSpace(part)||part.Length>255||part is "." or ".."||
            part.EndsWith('.')||part.EndsWith(' ')||part.Any(c=>char.IsControl(c)||c is '/' or '\\' or ':' or '<' or '>' or '|' or '?' or '*' or '"'))return false;
        // Windows device aliases are not ordinary directory entries.
        var stem=part.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem!="CON"&&stem!="PRN"&&stem!="AUX"&&stem!="NUL"&&
            !(stem.Length==4&&(stem.StartsWith("COM")||stem.StartsWith("LPT"))&&stem[3] is >= '0' and <= '9');
    }
    public static string Root(string folder)
    {
        if(!Path.IsPathFullyQualified(folder))throw new IOException("Choose an absolute local folder.");
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if(OperatingSystem.IsWindows()&&(root.StartsWith(@"\\")||root.StartsWith("//")))throw new IOException("Choose a local drive folder, not a network or device path.");
        if(string.Equals(root,Path.TrimEndingDirectorySeparator(Path.GetPathRoot(root)!),StringComparison.OrdinalIgnoreCase))
            throw new IOException("Do not share an entire drive.");
        if(!Directory.Exists(root))throw new DirectoryNotFoundException("Shared folder is unavailable.");
        // Reject reparse points along every ancestor, including junctions and symlinks.
        for(DirectoryInfo? d=new DirectoryInfo(root);d!=null;d=d.Parent)
            if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked folders are not supported.");
        return root;
    }
    public static string Resolve(FolderShare share,string[] parts,bool directory)
    {
        if(parts.Length>64||parts.Any(p=>!ValidPart(p)))throw new UnauthorizedAccessException("Invalid relative path.");
        var root=Root(share.Root);
        var current=root;
        foreach(var part in parts)
        {
            current=Path.GetFullPath(Path.Combine(current,part));
            if(!current.StartsWith(root+Path.DirectorySeparatorChar,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))
                throw new UnauthorizedAccessException("Outside shared directory.");
            var attrs=File.GetAttributes(current);
            if((attrs&FileAttributes.ReparsePoint)!=0)throw new UnauthorizedAccessException("Links are not shared.");
        }
        var attr=File.GetAttributes(current);
        if((attr&FileAttributes.ReparsePoint)!=0||directory!=attr.HasFlag(FileAttributes.Directory))
            throw new IOException("Entry type changed or unavailable.");
        return current;
    }
    public static string Relative(string[] parts)=>string.Join("/",parts);
    public static SharedEntry[] List(FolderShare share,string[] parts,int offset,out bool more)
    {
        if(offset<0)throw new FormatException("Invalid page.");
        var directory=Resolve(share,parts,true);
        var page=Directory.EnumerateFileSystemEntries(directory)
            .Select(p=>ReadEntry(p)).Where(x=>x!=null).Select(x=>x!)
            .OrderByDescending(x=>x.Directory).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase)
            .Skip(offset).Take(PageSize+1).ToArray();
        more=page.Length>PageSize;
        return page.Take(PageSize).ToArray();
    }
    private static SharedEntry? ReadEntry(string path)
    {
        try
        {
            var name=Path.GetFileName(path);var attrs=File.GetAttributes(path);
            if(!ValidPart(name)||(attrs&FileAttributes.ReparsePoint)!=0)return null;
            var isDir=attrs.HasFlag(FileAttributes.Directory);
            var changed=File.GetLastWriteTimeUtc(path);
            return new(name,isDir,isDir?0:new FileInfo(path).Length,new DateTimeOffset(changed).ToUnixTimeSeconds());
        }
        catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
    }
}
public sealed class ShareStore:IDisposable
{
    readonly object gate=new();
    readonly byte[] salt,key;
    readonly string path;
    ShareState state;
    bool disposed;
    static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public ShareStore(string path,Guid owner,string passphrase)
    {
        this.path=path;var bytes=File.Exists(path)?File.ReadAllBytes(path):null;
        if(bytes!=null&&(bytes.Length<44||bytes.Length>80_000_000))throw new FormatException("Invalid shared-folder history.");
        salt=bytes==null?RandomNumberGenerator.GetBytes(16):bytes[..16];
        key=Rfc2898DeriveBytes.Pbkdf2(passphrase,salt,600000,HashAlgorithmName.SHA256,32);
        try{state=bytes==null?new(owner,[],[]):Protocol.Decode<ShareState>(Protocol.Open(key,bytes[16..]));
            if(state.Owner!=owner)throw new CryptographicException("Shared-folder profile mismatch.");}
        catch{CryptographicOperations.ZeroMemory(key);throw;}
    }
    public ShareState Snapshot(){lock(gate){ObjectDisposedException.ThrowIf(disposed,this);return Protocol.Decode<ShareState>(Protocol.Encode(state));}}
    void Edit(Action<ShareState> edit)
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            var next=Protocol.Decode<ShareState>(Protocol.Encode(state));edit(next);var bytes=Protocol.Encode(next);
            if(bytes.Length>60_000_000)throw new IOException("Shared-folder audit metadata limit reached; no history was deleted.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{File.WriteAllBytes(temp,[..salt,..Protocol.Seal(key,bytes)]);File.Move(temp,path,true);state=next;}
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
    }
    static string Label(string label)
    {
        label=label.Trim();
        if(label.Length is <1 or >64||label.Any(char.IsControl))throw new FormatException("Use a folder label of 1–64 characters.");
        return label;
    }
    static Guid[] Allowed(IEnumerable<Guid> peers,Guid owner,bool all)
    {
        var ids=peers.Where(id=>id!=Guid.Empty&&id!=owner).Distinct().ToArray();
        if(ids.Length==0&&!all)throw new ArgumentException("Select at least one approved colleague.");
        if(ids.Length>1024)throw new ArgumentException("Too many explicit recipients.");
        return ids;
    }
    public Guid Create(string label,string root,IEnumerable<Guid> allowed,bool all)
    {
        root=ShareRules.Root(root);label=Label(label);
        var id=Guid.NewGuid();
        Edit(s=>{s.Shares.Add(new(id,label,root,Allowed(allowed,s.Owner,all),all,true));s.Events.Add(new(id,s.Owner,"Share created","",0,Now));});
        return id;
    }
    public void Update(Guid id,string label,IEnumerable<Guid> allowed,bool all)
    {
        label=Label(label);
        Edit(s=>{
            var old=s.Shares.First(x=>x.Id==id);
            if(!old.Enabled)throw new InvalidOperationException("Share has been stopped.");
            s.Shares[s.Shares.IndexOf(old)]=old with{Label=label,Allowed=Allowed(allowed,s.Owner,all),AllApproved=all};
            s.Events.Add(new(id,s.Owner,"Permissions updated","",0,Now));
        });
    }
    public void Stop(Guid id)
    {
        Edit(s=>{
            var old=s.Shares.First(x=>x.Id==id);
            s.Shares[s.Shares.IndexOf(old)]=old with{Enabled=false};
            s.Events.Add(new(id,s.Owner,"Sharing stopped (originals retained)","",0,Now));
        });
    }
    private static bool AllowedFor(FolderShare s,Guid peer)=>s.Enabled&&(s.AllApproved||s.Allowed.Contains(peer));
    // Only call for a peer whose office membership was authenticated over TLS.
    public FolderShare Authorize(Guid id,Guid peer)
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            var share=state.Shares.FirstOrDefault(x=>x.Id==id&&AllowedFor(x,peer));
            return share??throw new UnauthorizedAccessException("Share unavailable.");
        }
    }
    public bool CanRead(Guid id,Guid peer)
    {try{Authorize(id,peer);return true;}catch(UnauthorizedAccessException){return false;}}
    public ShareInfo[] Catalog(Guid peer,int offset,out bool more)
    {
        if(offset<0)throw new FormatException("Invalid page.");
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            var p=state.Shares.Where(x=>AllowedFor(x,peer)).OrderBy(x=>x.Label).ThenBy(x=>x.Id).Skip(offset).Take(ShareRules.PageSize+1).Select(s=>new ShareInfo(s.Id,s.Label)).ToArray();
            more=p.Length>ShareRules.PageSize;
            return p.Take(ShareRules.PageSize).ToArray();
        }
    }
    public void Audit(Guid share,Guid actor,string action,string relative,long bytes=0)
    {
        Edit(s=>s.Events.Add(new(share,actor,action,relative,bytes,Now)));
    }
    public void Dispose(){lock(gate){if(disposed)return;disposed=true;CryptographicOperations.ZeroMemory(key);}}
}
