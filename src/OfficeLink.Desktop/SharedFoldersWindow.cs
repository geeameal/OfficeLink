// SPDX-License-Identifier: MPL-2.0
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OfficeLink.Core;

namespace OfficeLink.Desktop;

internal sealed partial class OfficeWindow
{
    ShareStore? shares;
    SharedFolderService? shareService;
    Window? shareDialog;
    private record PeerChoice(Peer Peer){public override string ToString()=>Peer.Name+" · "+Peer.Id.ToString("N")[..8];}
    private record AccessChoice(Guid Id,string Name){public override string ToString()=>Name+" · "+Id.ToString("N")[..8];}
    private record LocalChoice(FolderShare Share){public override string ToString()=>Share.Label+"  |  "+(Share.Enabled?(Share.AllApproved?"All approved colleagues":Share.Allowed.Length+" selected colleagues"):"Stopped");}
    private record ShareChoice(ShareInfo Share){public override string ToString()=>Share.Label;}
    private record EntryChoice(SharedEntry Entry){public override string ToString()=> (Entry.Directory?"[Folder] ":"[File] ")+Entry.Name+(Entry.Directory?"":"  |  "+Bytes(Entry.Bytes));}
    Window ShareWindow(string title)=>new(){Title=title,Owner=this,Width=880,Height=660,MinWidth=620,MinHeight=500,WindowStartupLocation=WindowStartupLocation.CenterOwner};
    static TextBlock ShareText(string label)=>new(){Text=label,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)};
    static void DockTop(DockPanel panel,UIElement element){DockPanel.SetDock(element,Dock.Top);panel.Children.Add(element);}
    static void DockBottom(DockPanel panel,UIElement element){DockPanel.SetDock(element,Dock.Bottom);panel.Children.Add(element);}
    static void ShareButton(Panel panel,string label,Action action,Window owner)
    {
        var b=new Button{Content=label,Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,6,6)};
        b.Click+=(_,_)=>{try{action();}catch(Exception e){MessageBox.Show(owner,e.Message,"OfficeLink");}};
        panel.Children.Add(b);
    }
    void ManageShares()
    {
        var local=shares??throw new InvalidOperationException("Shared folders unavailable.");
        var session=generation;
        var dialog=ShareWindow("My shared folders");shareDialog=dialog;
        var root=new DockPanel{Margin=new Thickness(20)};dialog.Content=root;
        DockTop(root,new TextBlock{Text="My shared folders",FontSize=24,FontWeight=FontWeights.SemiBold});
        DockTop(root,ShareText("Choose a folder already on this PC. Authorized colleagues can browse and download files while OfficeLink is unlocked. They cannot change or delete originals."));
        var actions=new WrapPanel();DockTop(root,actions);
        var details=ShareText("Select a share.");DockBottom(root,details);
        var log=new ListBox{Height=170};DockBottom(root,log);
        DockBottom(root,ShareText("Local audit history · selected share"));
        var rows=new ListBox();root.Children.Add(rows);
        void Refresh(Guid? selected=null)
        {
            var state=local.Snapshot();
            var items=state.Shares.Select(x=>new LocalChoice(x)).ToArray();
            rows.ItemsSource=items;
            rows.SelectedItem=selected.HasValue?items.FirstOrDefault(x=>x.Share.Id==selected.Value):items.FirstOrDefault();
        }
        void ShowDetails()
        {
            if(rows.SelectedItem is not LocalChoice choice){details.Text="Select a share.";log.ItemsSource=null;return;}
            var sh=choice.Share;
            var state=local.Snapshot();var cs=chatStore!.Snapshot();
            details.Text=sh.Root+"\nAccess: "+(sh.AllApproved?"All approved colleagues (including future members)":string.Join(", ",sh.Allowed.Select(x=>ContactName(cs,x))))+" · "+(sh.Enabled?"Active":"Stopped");
            log.ItemsSource=state.Events.Where(x=>x.Share==sh.Id).OrderByDescending(x=>x.At).Select(x=>Date(x.At)+" | "+ContactName(cs,x.Actor)+" | "+x.Action+" | "+x.Relative+(x.Bytes>0?" | "+Bytes(x.Bytes):"")).ToArray();
        }
        rows.SelectionChanged+=(_,_)=>ShowDetails();
        ShareButton(actions,"Share a folder",()=>{
            var picker=new OpenFolderDialog{Title="Choose an existing local folder",Multiselect=false};
            if(picker.ShowDialog(dialog)!=true||session!=generation)return;
            var chosen=EditShare(dialog,picker.FolderName,null,session);
            if(chosen!=null&&session==generation)Refresh(chosen);
        },dialog);
        ShareButton(actions,"Edit access",()=>{
            if(rows.SelectedItem is not LocalChoice c||!c.Share.Enabled)throw new InvalidOperationException("Select an active share.");
            var chosen=EditShare(dialog,c.Share.Root,c.Share,session);
            if(chosen!=null&&session==generation)Refresh(chosen);
        },dialog);
        ShareButton(actions,"Stop sharing",()=>{
            if(rows.SelectedItem is not LocalChoice c||!c.Share.Enabled)return;
            if(MessageBox.Show(dialog,"Stop access to "+c.Share.Label+"? Its original folder and audit records will remain; previously downloaded copies cannot be recalled.","Stop sharing",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes)
            {if(session!=generation)return;local.Stop(c.Share.Id);Refresh(c.Share.Id);}
        },dialog);
        ShareButton(actions,"Refresh audit",()=>{Refresh((rows.SelectedItem as LocalChoice)?.Share.Id);},dialog);
        ShareButton(actions,"Export audit CSV",()=>{
            var picker=new SaveFileDialog{Title="Export shared-folder audit (unencrypted CSV)",Filter="CSV files (*.csv)|*.csv",FileName="OfficeLink-shared-folder-audit.csv",AddExtension=true,OverwritePrompt=true};
            if(picker.ShowDialog(dialog)!=true||session!=generation)return;
            var state=local.Snapshot();var cs=chatStore!.Snapshot();
            static string Q(string v)
            {
                if(v.Length>0&&("=+-@".Contains(v[0])||char.IsWhiteSpace(v[0])))v="'"+v;
                return "\""+v.Replace("\"","\"\"")+"\"";
            }
            using var output=new StreamWriter(new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None),new UTF8Encoding(true));
            output.WriteLine("UTC,Share ID,Folder label,Actor ID,Actor,Action,Relative path,Bytes");
            foreach(var e in state.Events)
                output.WriteLine(string.Join(",",new[]{Q(DateTimeOffset.FromUnixTimeSeconds(e.At).ToString("O")),Q(e.Share.ToString()),Q(state.Shares.FirstOrDefault(x=>x.Id==e.Share)?.Label??""),Q(e.Actor.ToString()),Q(ContactName(cs,e.Actor)),Q(e.Action),Q(e.Relative),e.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture)}));
            MessageBox.Show(dialog,"Audit exported. Keep this unencrypted CSV private.","OfficeLink");
        },dialog);
        Refresh();
        dialog.Closed+=(_,_)=>{if(shareDialog==dialog)shareDialog=null;};
        dialog.ShowDialog();
    }
    Guid? EditShare(Window owner,string folder,FolderShare? existing,int session)
    {
        var dialog=new Window{Title=existing==null?"Share folder":"Edit folder access",Owner=owner,Width=590,Height=490,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var root=new DockPanel{Margin=new Thickness(18)};dialog.Content=root;
        DockTop(root,ShareText("Folder: "+folder));
        DockTop(root,ShareText("Display name"));
        var label=new TextBox{Text=existing?.Label??Path.GetFileName(folder),MaxLength=64,Padding=new Thickness(6)};DockTop(root,label);
        var all=new CheckBox{Content="All approved office members, including future members",IsChecked=existing?.AllApproved??false,Margin=new Thickness(0,12,0,8)};DockTop(root,all);
        DockTop(root,ShareText("Or select approved colleagues below (Ctrl/Shift to select multiple)."));
        var actions=new WrapPanel();DockBottom(root,actions);
        var list=new ListBox{SelectionMode=SelectionMode.Extended};
        var known=chatStore!.Snapshot().Contacts.Select(x=>new AccessChoice(x.Id,x.Name)).Concat(discovery!.Snapshot().Select(x=>new AccessChoice(x.Id,x.Name))).Concat((existing?.Allowed??[]).Select(x=>new AccessChoice(x,"Previously selected member"))).DistinctBy(x=>x.Id).OrderBy(x=>x.Name).ToArray();
        list.ItemsSource=known;root.Children.Add(list);
        if(existing!=null)foreach(var x in known.Where(x=>existing.Allowed.Contains(x.Id)))list.SelectedItems.Add(x);
        list.IsEnabled=all.IsChecked!=true;all.Checked+=(_,_)=>list.IsEnabled=false;all.Unchecked+=(_,_)=>list.IsEnabled=true;
        Guid? result=null;
        ShareButton(actions,"Save permissions",()=>{
            if(session!=generation||shares==null)return;
            var ids=list.SelectedItems.Cast<AccessChoice>().Select(x=>x.Id).ToArray();
            if(all.IsChecked==true&&MessageBox.Show(dialog,"This includes every approved office member, including future members. Continue?","Confirm office-wide access",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            if(session!=generation||shares==null)return;
            if(existing==null)result=shares.Create(label.Text,folder,ids,all.IsChecked==true);
            else{shares.Update(existing.Id,label.Text,ids,all.IsChecked==true);result=existing.Id;}
            dialog.Close();
        },dialog);
        ShareButton(actions,"Cancel",()=>dialog.Close(),dialog);
        dialog.ShowDialog();return result;
    }
    void BrowseShares()
    {
        var service=shareService??throw new InvalidOperationException("Shared folders unavailable.");
        var dialog=ShareWindow("Browse office folders");shareDialog=dialog;
        var cancellation=new CancellationTokenSource();var token=cancellation.Token;
        var session=generation;
        var root=new DockPanel{Margin=new Thickness(20)};dialog.Content=root;
        DockTop(root,new TextBlock{Text="Office shared folders",FontSize=24,FontWeight=FontWeights.SemiBold});
        DockTop(root,ShareText("Select an online colleague. Only folders they have granted you permission to access appear. Originals remain on their computer."));
        var host=new ComboBox{MinHeight=32};DockTop(root,host);
        var actions=new WrapPanel{Margin=new Thickness(0,8,0,0)};DockTop(root,actions);
        var location=ShareText("Choose a host, then Load folders.");DockTop(root,location);
        var status=ShareText("");DockBottom(root,status);
        var rows=new ListBox();root.Children.Add(rows);
        Guid? shareId=null;string shareLabel="";string[] parts=[];int page=0;bool more=false,busy=false;
        Peer? current=null;
        void RefreshHosts()
        {
            var old=(host.SelectedItem as PeerChoice)?.Peer.Id;
            var items=discovery!.Snapshot().Select(x=>new PeerChoice(x)).ToArray();
            host.ItemsSource=items;host.SelectedItem=items.FirstOrDefault(x=>x.Peer.Id==old)??items.FirstOrDefault();
        }
        async Task Run(Func<Task> work)
        {
            if(busy||token.IsCancellationRequested||session!=generation)return;
            busy=true;root.IsEnabled=false;
            try{await work();}
            catch(OperationCanceledException){if(!token.IsCancellationRequested)status.Text="Request timed out or was cancelled.";}
            catch(Exception e){if(!token.IsCancellationRequested)status.Text=e.Message;}
            finally{busy=false;if(!token.IsCancellationRequested)root.IsEnabled=true;}
        }
        async Task LoadPage()
        {
            if(current==null)throw new InvalidOperationException("Choose an online colleague.");
            var reply=await service.Query(current,shareId.HasValue?new ShareRequest("list",shareId.Value,parts,page):new ShareRequest("catalog",Offset:page),token);
            if(token.IsCancellationRequested||session!=generation)return;
            more=reply.More;
            if(shareId.HasValue)rows.ItemsSource=(reply.Entries??[]).Select(x=>new EntryChoice(x)).ToArray();
            else rows.ItemsSource=(reply.Shares??[]).Select(x=>new ShareChoice(x)).ToArray();
            location.Text=current.Name+" / "+(shareId.HasValue?shareLabel+(parts.Length>0?"/"+string.Join("/",parts):""):"Shared folders")+"  ·  Page "+(page/ShareRules.PageSize+1);
            status.Text=rows.Items.Count==0?"No accessible entries.":more?"More entries are available.":"Select a folder to open or a file to download.";
        }
        void Start()
        {
            if(host.SelectedItem is not PeerChoice choice){status.Text="No online colleague selected.";return;}
            current=choice.Peer;shareId=null;shareLabel="";parts=[];page=0;more=false;rows.ItemsSource=null;_ = Run(LoadPage);
        }
        async Task OpenSelected()
        {
            if(rows.SelectedItem is ShareChoice sh){shareId=sh.Share.Id;shareLabel=sh.Share.Label;parts=[];page=0;rows.ItemsSource=null;await LoadPage();}
            else if(rows.SelectedItem is EntryChoice entry&&entry.Entry.Directory){parts=[..parts,entry.Entry.Name];page=0;rows.ItemsSource=null;await LoadPage();}
            else if(rows.SelectedItem is EntryChoice file)
            {
                var picker=new SaveFileDialog{Title="Save a copy (original remains on host)",FileName=file.Entry.Name,AddExtension=false,OverwritePrompt=true};
                if(picker.ShowDialog(dialog)!=true||token.IsCancellationRequested||session!=generation)return;
                if(File.Exists(picker.FileName))throw new IOException("Choose a new filename. Existing files are never replaced.");
                status.Text="Preparing secure download…";
                var progress=new Progress<long>(n=>{if(!token.IsCancellationRequested)status.Text=Bytes(n)+" received";});
                await service.Download(current!,shareId!.Value,[..parts,file.Entry.Name],picker.FileName,token,progress);
                if(!token.IsCancellationRequested)status.Text="Verified copy saved: "+picker.FileName;
            }
        }
        ShareButton(actions,"Refresh colleagues",()=>{RefreshHosts();status.Text="Select a colleague and Load folders.";},dialog);
        ShareButton(actions,"Load folders",Start,dialog);
        ShareButton(actions,"Open / download",()=>{_=Run(OpenSelected);},dialog);
        ShareButton(actions,"Up",()=>{_=Run(async()=>{
            if(shareId==null)return;
            if(parts.Length>0)parts=parts[..^1];else{shareId=null;shareLabel="";}
            page=0;rows.ItemsSource=null;await LoadPage();
        });},dialog);
        ShareButton(actions,"Previous page",()=>{_=Run(async()=>{if(page>0){page-=ShareRules.PageSize;await LoadPage();}});},dialog);
        ShareButton(actions,"Next page",()=>{_=Run(async()=>{if(more){page+=ShareRules.PageSize;await LoadPage();}});},dialog);
        rows.MouseDoubleClick+=(_,_)=>{_=Run(OpenSelected);};
        dialog.Closed+=(_,_)=>{cancellation.Cancel();if(shareDialog==dialog)shareDialog=null;};
        RefreshHosts();dialog.ShowDialog();
    }
}
