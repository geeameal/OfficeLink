// SPDX-License-Identifier: MPL-2.0
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OfficeLink.Core;

namespace OfficeLink.Desktop;

internal sealed class OfficeWindow : Window
{
    readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OfficeLink", "preview.olprofile");
    readonly Brush ink = new SolidColorBrush(Color.FromRgb(27, 43, 57));
    readonly Brush blue = new SolidColorBrush(Color.FromRgb(24, 101, 122));
    readonly Brush mute = new SolidColorBrush(Color.FromRgb(93, 112, 126));
    StackPanel content = null!;
    Profile? profile;
    string? password;
    Discovery? discovery;
    DispatcherTimer? timer;
    TextBlock? status;
    ListBox? conversations;
    ListBox? timeline;
    TextBox? composer;
    TextBlock? chatTitle;
    Messenger? messenger;
    ChatStore? chatStore;
    Guid[]? activeMembers;
    string listSignature="", timelineSignature="";
    int generation;
    Window? groupDialog;
    readonly DispatcherTimer lockTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size; public uint Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll")] private static extern bool FlashWindow(nint hwnd, bool invert);
    private bool IsIdle()
    {
        var input=new LastInput { Size=(uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount-input.Time)>=300000;
    }
    private void SessionChanged(object sender, SessionSwitchEventArgs e)
    {
        if(e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Dispatcher.BeginInvoke(new Action(()=>{ if(profile!=null) RenderStart(); }));
    }
    private record Conv(Guid[] Members,string Key,string Label,int Unread)
    {
        public override string ToString()=>Label+(Unread>0 ? "   • "+Unread : "");
    }
    public OfficeWindow()
    {
        Title = "OfficeLink v0.2 · Messenger preview";
        Width = 1060; Height = 780; MinWidth = 760; MinHeight = 610;
        Background = new SolidColorBrush(Color.FromRgb(241, 245, 247));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Closed += (_, _) => { lockTimer.Stop(); SystemEvents.SessionSwitch -= SessionChanged; StopDiscovery(); };
        SystemEvents.SessionSwitch += SessionChanged;
        lockTimer.Tick += (_,_)=> { if(profile!=null && IsIdle()) RenderStart(); };
        lockTimer.Start();
        RenderStart();
    }
    void Page(string heading, string detail)
    {
        var shell = new DockPanel { Margin = new Thickness(32) };
        var top = new StackPanel { Margin = new Thickness(0,0,0,20) };
        top.Children.Add(new TextBlock { Text = "OfficeLink", Foreground = blue, FontWeight = FontWeights.Bold, FontSize = 24 });
        top.Children.Add(new TextBlock { Text = "DEVELOPMENT PREVIEW · Do not use for sensitive data", Foreground = mute, FontSize = 12 });
        DockPanel.SetDock(top, Dock.Top); shell.Children.Add(top);
        var card = new Border { Background = Brushes.White, Padding = new Thickness(25), CornerRadius = new CornerRadius(12) };
        content = new StackPanel();
        card.Child = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        shell.Children.Add(card); Content = shell;
        content.Children.Add(new TextBlock { Text = heading, FontSize = 27, FontWeight = FontWeights.SemiBold, Foreground = ink, TextWrapping = TextWrapping.Wrap });
        Note(detail);
    }
    void Note(string text)
    {
        content.Children.Add(new TextBlock { Text = text, Foreground = mute, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,12) });
    }
    TextBox Field(string name, string initial = "", bool multi = false)
    {
        content.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Foreground = ink });
        var box = new TextBox { Text = initial, Padding = new Thickness(9), FontSize = 14, Margin = new Thickness(0,6,0,12),
            AcceptsReturn = multi, TextWrapping = TextWrapping.Wrap, MaxLength = multi ? 12000 : 64,
            MinHeight = multi ? 65 : 34, VerticalScrollBarVisibility = multi ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled };
        content.Children.Add(box); return box;
    }
    PasswordBox Password(string name)
    {
        content.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Foreground = ink });
        var box = new PasswordBox { Padding = new Thickness(9), FontSize = 14, Margin = new Thickness(0,6,0,12), MaxLength = 256 };
        content.Children.Add(box); return box;
    }
    void Button(string label, Action action, bool primary = true)
    {
        var b = new Button { Content = label, Height = 40, HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0,4,0,8), Background = primary ? blue : Brushes.White, Foreground = primary ? Brushes.White : ink,
            BorderBrush = primary ? blue : mute, FontSize = 14, FontWeight = FontWeights.SemiBold };
        b.Click += (_, _) => { try { action(); } catch (Exception e) { MessageBox.Show(this, e.Message, "OfficeLink", MessageBoxButton.OK, MessageBoxImage.Warning); } };
        content.Children.Add(b);
    }
    void RenderStart()
    {
        StopDiscovery();
        profile = null; password = null;
        if (File.Exists(path))
        {
            Page("Unlock your profile", "Enter your local passphrase. Your office identity is encrypted at rest.");
            var pin = Password("Passphrase");
            Button("Unlock", () =>
            {
                try
                {
                    var p = Vault.Unlock(File.ReadAllBytes(path), pin.Password);
                    profile = p; password = pin.Password; pin.Clear(); Home();
                }
                catch (System.Security.Cryptography.CryptographicException)
                {
                    pin.Clear();
                    MessageBox.Show(this, "Incorrect passphrase or damaged profile. The profile has not been changed.", "OfficeLink");
                }
            });
            return;
        }
        Page("Connect your office", "Create a new office or request administrator approval to join an existing one. No server is required.");
        Button("Create office", () => Enrollment(true));
        Button("Join office", () => Enrollment(false), false);
    }
    void Enrollment(bool create)
    {
        Page(create ? "Create an office" : "Request membership", "Choose the name your colleagues will recognize and protect your local identity.");
        var name = Field("Employee name");
        var office = create ? Field("Office name") : null;
        var pass = Password("Passphrase (12+ characters)");
        var confirm = Password("Confirm passphrase");
        Button(create ? "Create office" : "Generate enrollment request", () =>
        {
            if (pass.Password.Length < 12 || pass.Password != confirm.Password) throw new ArgumentException("Use matching passphrases of at least 12 characters.");
            profile = create ? Protocol.CreateOffice(office!.Text, name.Text) : Protocol.NewRequest(name.Text);
            password = pass.Password;
            Save(true); pass.Clear(); confirm.Clear(); Home();
        });
        Button("Back", RenderStart, false);
    }
    void Save(bool first = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (first && File.Exists(path)) throw new IOException("Profile already exists.");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temp, Vault.Lock(profile!, password!));
        try { File.Move(temp, path, !first); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    void Home()
    {
        StopDiscovery();
        if(profile?.Membership==null){ Pending(); return; }
        var a=profile.Membership;
        Page(a.OfficeName, "Office messenger · "+profile.Name);
        status=new TextBlock { Foreground=mute, FontSize=13, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,8) };
        content.Children.Add(status);
        var toolbar=new WrapPanel { Margin=new Thickness(0,0,0,12) };
        void Tool(string label,Action action)
        {
            var b=new Button { Content=label,Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,8,0),Foreground=ink,Background=Brushes.White };
            b.Click+=(_,_)=>{try{action();}catch(Exception e){MessageBox.Show(this,e.Message,"OfficeLink");}};
            toolbar.Children.Add(b);
        }
        Tool("New group",NewGroup);
        Tool("Office fingerprint",()=>MessageBox.Show(this,Protocol.Fingerprint(a),"Verify office fingerprint"));
        if(profile.RootPrivate!=null) Tool("Approve member",ApproveScreen);
        Tool("Lock",RenderStart);
        content.Children.Add(toolbar);
        var layout=new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(260) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
        var side=new StackPanel { Margin=new Thickness(0,0,14,0) };
        side.Children.Add(new TextBlock { Text="Conversations", FontSize=16, FontWeight=FontWeights.SemiBold, Foreground=ink,Margin=new Thickness(0,0,0,8) });
        conversations=new ListBox { Height=450,BorderBrush=Brushes.LightGray,HorizontalContentAlignment=HorizontalAlignment.Stretch };
        conversations.SelectionChanged+=(_,_)=>
        {
            if(conversations.SelectedItem is Conv c) { activeMembers=c.Members; timelineSignature=""; Refresh(); }
        };
        side.Children.Add(conversations); layout.Children.Add(side);
        var chat=new Grid();
        chat.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        chat.RowDefinitions.Add(new RowDefinition { Height=new GridLength(350) });
        chat.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
        Grid.SetColumn(chat,1);layout.Children.Add(chat);
        chatTitle=new TextBlock { Text="Select a colleague to start chatting",FontWeight=FontWeights.SemiBold,FontSize=17,Foreground=ink,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8) };
        chat.Children.Add(chatTitle);
        timeline=new ListBox { Background=new SolidColorBrush(Color.FromRgb(241,245,247)),BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(timeline,ScrollBarVisibility.Disabled);
        Grid.SetRow(timeline,1);chat.Children.Add(timeline);
        var sendBar=new DockPanel { Margin=new Thickness(0,10,0,0) };
        var send=new Button { Content="Send", MinWidth=75,Padding=new Thickness(14,10,14,10),Background=blue,Foreground=Brushes.White };
        send.Click+=(_,_)=>{try{SendMessage();}catch(Exception e){MessageBox.Show(this,e.Message,"OfficeLink");}};
        DockPanel.SetDock(send,Dock.Right); sendBar.Children.Add(send);
        composer=new TextBox { MaxLength=4000,MinHeight=56,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(10),Margin=new Thickness(0,0,8,0) };
        composer.ToolTip="Write a message. Ctrl+Enter to send.";
        composer.PreviewKeyDown+=(_,e)=>{ if(e.Key==System.Windows.Input.Key.Enter && System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control))
            { e.Handled=true;try{SendMessage();}catch(Exception ex){MessageBox.Show(this,ex.Message,"OfficeLink");} } };
        sendBar.Children.Add(composer);Grid.SetRow(sendBar,2);chat.Children.Add(sendBar);
        content.Children.Add(layout);
        Note("Private messages use verified TLS. Offline messages wait on this computer until the recipient reconnects. Fixed-roster groups send an individual copy to each member.");
        try
        {
            var owner=Protocol.ReadMember(a).Id;
            chatStore=new ChatStore(Path.Combine(Path.GetDirectoryName(path)!,"chat-"+owner.ToString("N")+".olprofile"),owner,password!);
            discovery=new Discovery(profile);
            var session=generation;
            messenger=new Messenger(profile,chatStore,discovery.Snapshot,(member,frame)=>
                Dispatcher.BeginInvoke(new Action(()=>
                {
                    if(session!=generation || chatStore==null) return;
                    if(!IsActive || activeMembers==null || ChatProtocol.Conversation(activeMembers)!=ChatProtocol.Conversation(frame.Message!.Members))
                    {
                        try { System.Media.SystemSounds.Asterisk.Play(); FlashWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle,true); } catch { }
                    }
                    Refresh();
                })));
        }
        catch(Exception e)
        {
            StopDiscovery(); status.Text="Could not start messaging: "+e.Message; return;
        }
        timer=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
        timer.Tick+=(_,_)=>Refresh();
        timer.Start();Refresh();
    }
    void SendMessage()
    {
        if(activeMembers==null || chatStore==null || composer==null) throw new InvalidOperationException("Choose a colleague or group first.");
        chatStore.Queue(activeMembers,composer.Text);
        composer.Clear();timelineSignature="";Refresh();
    }
    string ContactName(ChatState s, Guid id) => id==s.Owner ? (profile?.Name ?? "You") :
        s.Contacts.FirstOrDefault(c=>c.Id==id)?.Name ?? ("Member "+id.ToString("N")[..8]);
    string ConvName(ChatState s, Guid[] ids) => ids.Length==2 ?
        ContactName(s,ids.Single(i=>i!=s.Owner)) : string.Join(", ",ids.Where(i=>i!=s.Owner).Select(i=>ContactName(s,i)));
    void NewGroup()
    {
        if(chatStore==null) throw new InvalidOperationException("Messenger unavailable.");
        var s=chatStore.Snapshot();
        var dialog=new Window { Title="New group",Owner=this,Width=470,Height=490,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        groupDialog=dialog;
        var pane=new DockPanel { Margin=new Thickness(18) };
        var label=new TextBlock { Text="Select at least two colleagues. Membership is fixed for this conversation.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10) };
        DockPanel.SetDock(label,Dock.Top);pane.Children.Add(label);
        var select=new ListBox { SelectionMode=SelectionMode.Multiple,ItemsSource=s.Contacts.OrderBy(x=>x.Name),DisplayMemberPath="Name" };
        var button=new Button { Content="Start group",Height=40,Margin=new Thickness(0,10,0,0),Background=blue,Foreground=Brushes.White };
        button.Click+=(_,_)=>{
            if(select.SelectedItems.Count<2 || select.SelectedItems.Count>31){MessageBox.Show(dialog,"Select 2–31 colleagues.");return;}
            activeMembers=ChatProtocol.Roster(select.SelectedItems.Cast<Contact>().Select(c=>c.Id).Append(s.Owner));dialog.DialogResult=true;
        };
        DockPanel.SetDock(button,Dock.Bottom);pane.Children.Add(button);pane.Children.Add(select);dialog.Content=pane;
        if(dialog.ShowDialog()==true && chatStore!=null){listSignature="";timelineSignature="";Refresh();}
        groupDialog=null;
    }
    void Refresh()
    {
        if(chatStore==null || discovery==null || status==null || conversations==null || timeline==null || chatTitle==null) return;
        try
        {
            var peers=discovery.Snapshot();
            chatStore.Observe(peers);
            var s=chatStore.Snapshot();
            if(activeMembers!=null && IsActive && WindowState!=WindowState.Minimized)
            {
                chatStore.MarkRead(ChatProtocol.Conversation(activeMembers));
                s=chatStore.Snapshot();
            }
            status.Text=peers.Count+" online   ·   "+s.Outbox.Count+" queued   ·   "+(messenger?.Error??discovery.Error??"LAN connected");
            var online=peers.Select(p=>p.Id).ToHashSet();
            var rosters=s.Contacts.Select(c=>ChatProtocol.Roster([s.Owner,c.Id])).Concat(s.Messages.Select(m=>m.Members)).ToList();
            if(activeMembers!=null) rosters.Add(activeMembers);
            var choices=rosters.GroupBy(ChatProtocol.Conversation).Select(g=>
            {
                var members=g.First();
                var name=ConvName(s,members);
                if(members.Length==2)
                {
                    var id=members.Single(i=>i!=s.Owner);
                    var contact=s.Contacts.FirstOrDefault(c=>c.Id==id);
                    name += online.Contains(id) ? "  · Online" : contact!=null && contact.LastSeen>0 ? "  · Last seen "+DateTimeOffset.FromUnixTimeSeconds(contact.LastSeen).ToLocalTime().ToString("MMM d HH:mm") : "  · Unknown";
                }
                else name="Group ("+members.Length+") · "+name;
                return new Conv(members,g.Key,name,s.Messages.Count(m=>m.Sender!=s.Owner && ChatProtocol.Conversation(m.Members)==g.Key && !s.Read.Contains(m.Id)));
            }).OrderByDescending(c=>c.Unread).ThenBy(c=>c.Label).ToArray();
            var signature=string.Join("|",choices.Select(c=>c.Key+c.Label+c.Unread));
            if(signature!=listSignature)
            {
                listSignature=signature;
                var active=activeMembers==null ? null : ChatProtocol.Conversation(activeMembers);
                conversations.ItemsSource=choices;
                if(active!=null) conversations.SelectedItem=choices.FirstOrDefault(c=>c.Key==active);
            }
            if(activeMembers==null){chatTitle.Text="Select a colleague to start chatting";timeline.Items.Clear();return;}
            var key=ChatProtocol.Conversation(activeMembers);
            chatTitle.Text=ConvName(s,activeMembers);
            var msgs=s.Messages.Where(m=>ChatProtocol.Conversation(m.Members)==key).OrderBy(m=>m.Sent).ThenBy(m=>m.Id).ToArray();
            string State(ChatMessage m)
            {
                if(m.Sender!=s.Owner)return "";
                var r=s.Receipts.Where(x=>x.MessageId==m.Id).ToArray();
                if(r.Length==0)return "Queued";
                var seen=r.Count(x=>x.Seen!=null);var delivered=r.Count(x=>x.Delivered!=null);
                return seen==r.Length?"Seen":delivered==r.Length?(seen>0?"Seen "+seen+"/"+r.Length:"Delivered"):
                    delivered>0?"Delivered "+delivered+"/"+r.Length:"Queued";
            }
            var msig=key+"|"+string.Join("|",msgs.Select(m=>m.Id+State(m)));
            if(msig!=timelineSignature)
            {
                timelineSignature=msig;timeline.Items.Clear();
                foreach(var m in msgs)
                {
                    var mine=m.Sender==s.Owner;
                    var bubble=new Border { Background=mine?blue:Brushes.White,CornerRadius=new CornerRadius(9),Padding=new Thickness(12),
                        Margin=new Thickness(mine?45:4,4,mine?4:45,4),HorizontalAlignment=mine?HorizontalAlignment.Right:HorizontalAlignment.Left,MaxWidth=460 };
                    var stack=new StackPanel();
                    stack.Children.Add(new TextBlock {Text=mine?"You":ContactName(s,m.Sender),Foreground=mine?Brushes.White:ink,FontWeight=FontWeights.SemiBold,FontSize=12});
                    stack.Children.Add(new TextBlock {Text=m.Text,TextWrapping=TextWrapping.Wrap,Foreground=mine?Brushes.White:ink,FontSize=14,Margin=new Thickness(0,4,0,4)});
                    stack.Children.Add(new TextBlock {Text=DateTimeOffset.FromUnixTimeSeconds(m.Sent).ToLocalTime().ToString("MMM d, h:mm tt")+"   "+State(m),Foreground=mine?Brushes.White:mute,FontSize=11});
                    bubble.Child=stack;timeline.Items.Add(bubble);
                }
                if(timeline.Items.Count>0)timeline.ScrollIntoView(timeline.Items[timeline.Items.Count-1]);
            }
            var unread=s.Messages.Count(m=>m.Sender!=s.Owner && !s.Read.Contains(m.Id));
            Title=unread==0?"OfficeLink v0.2 · Messenger preview":"("+unread+") OfficeLink v0.2";
        }
        catch(Exception e){status.Text="Local messenger issue: "+e.Message;}
    }
    void Pending()
    {
        Page("Awaiting approval", "Copy this request to your office administrator. The administrator must confirm your identity before approving it.");
        var request = Field("Enrollment request", Protocol.Token(Protocol.GetRequest(profile!)), true); request.IsReadOnly = true;
        Button("Copy request", () => Clipboard.SetText(request.Text));
        var approval = Field("Paste private approval token", "", true);
        Button("Review approval", () =>
        {
            var a = Protocol.Untoken<Approval>(approval.Text.Trim());
            var enrolled = Protocol.Accept(profile!, a);
            if (MessageBox.Show(this, "Verify this fingerprint with the administrator in person before accepting:\n\n" +
                Protocol.Fingerprint(a) + "\n\nJoin " + a.OfficeName + "?", "Verify office", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            profile = enrolled; Save(); Home();
        });
        Button("Lock", RenderStart, false);
    }
    void ApproveScreen()
    {
        StopDiscovery();
        Page("Approve an employee", "Verify the employee and their device in person. Approval tokens contain the office discovery key: give them privately to the requesting employee.");
        var request = Field("Paste enrollment request", "", true);
        var result = Field("Private approval token", "", true); result.IsReadOnly = true;
        Button("Approve and create token", () =>
        {
            var req = Protocol.Untoken<Request>(request.Text.Trim());
            if (MessageBox.Show(this, "Approve the device request for " + req.Name + "? Verify the requester personally.", "Confirm member", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            result.Text = Protocol.Token(Protocol.Approve(profile!, req));
        });
        Button("Copy approval", () => { if (result.Text.Length > 0) Clipboard.SetText(result.Text); }, false);
        Button("Back to office", Home, false);
    }
    void StopDiscovery()
    {
        generation++;
        if(groupDialog!=null && groupDialog.IsVisible)groupDialog.Close();
        timer?.Stop();timer=null;
        messenger?.Dispose();messenger=null;
        discovery?.Dispose();discovery=null;
        chatStore?.Dispose();chatStore=null;
        activeMembers=null;listSignature="";timelineSignature="";conversations=null;timeline=null;composer=null;chatTitle=null;
        Title="OfficeLink v0.2 · Messenger preview";
    }
}
