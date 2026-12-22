// SPDX-License-Identifier: MPL-2.0
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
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
    ListBox? list;
    public OfficeWindow()
    {
        Title = "OfficeLink · Development preview";
        Width = 850; Height = 730; MinWidth = 620; MinHeight = 570;
        Background = new SolidColorBrush(Color.FromRgb(241, 245, 247));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Closed += (_, _) => StopDiscovery();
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
        if (profile?.Membership == null) { Pending(); return; }
        var a = profile.Membership;
        Page(a.OfficeName, "Signed LAN discovery · " + profile.Name);
        status = new TextBlock { Foreground = mute, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0,4,0,12), FontSize = 14 };
        content.Children.Add(status);
        content.Children.Add(new TextBlock { Text = "Online colleagues", FontWeight = FontWeights.SemiBold, FontSize = 18, Foreground = ink });
        list = new ListBox { MinHeight = 110, MaxHeight = 190, Margin = new Thickness(0,8,0,12), BorderBrush = Brushes.LightGray };
        content.Children.Add(list);
        Note("Office root fingerprint (compare in person when approving a device): " + Protocol.Fingerprint(a));
        Button("Copy office fingerprint", () => Clipboard.SetText(Protocol.Fingerprint(a)), false);
        if (profile.RootPrivate != null) Button("Approve a membership request", ApproveScreen);
        Button("Lock", RenderStart, false);
        try { discovery = new Discovery(profile); }
        catch (Exception e) { status.Text = "Could not start discovery: " + e.Message; return; }
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => RefreshPeers();
        timer.Start(); RefreshPeers();
    }
    void RefreshPeers()
    {
        if (discovery == null || list == null || status == null) return;
        var peers = discovery.Snapshot();
        status.Text = discovery.Error ?? (peers.Count + " verified peer(s) online · IPv4 UDP 42076");
        list.ItemsSource = peers.Count == 0 ? new[] { "Waiting for approved colleagues on this LAN…" }
            : peers.Select(p => p.Name + "   ·   Online   ·   " + p.Id.ToString("N")[..8]).ToArray();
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
        timer?.Stop(); timer = null;
        discovery?.Dispose(); discovery = null;
    }
}
