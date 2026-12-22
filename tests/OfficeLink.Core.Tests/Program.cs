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
