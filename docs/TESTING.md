# Verification

Automated: run `dotnet run --project tests/OfficeLink.Core.Tests`. Negative tests cover wrong office key, modified packets, forged member signature, wrong root, stale presence, and approval bound to the requesting key. These are protocol tests, not a security audit.

Manual Windows tests:
- Create two profiles on distinct PCs, approve the second via the request/approval flow, compare the office root fingerprint and verify mutual discovery within 10 seconds.
- Close/lock one app; verify the other removes it after about 15 seconds. Unlock again.
- Try a non-member on the same Wi-Fi; it must not be shown as a valid peer. Try another office; neither office should display the other.
- Restart the app; verify local unlock requires the correct passphrase. Check incorrect approval and access on an untrusted network.
- Test private firewall, guest isolation, clock drift, disconnected network, and invalid UDP traffic.
- No sensitive data during preview tests. Files and messaging are not implemented.

## v0.2
Automated protocol runner includes real TCP/TLS loopback, wrong-root/recipient rejection, message deduplication, durable ACK, seen receipt, per-recipient group fanout, encrypted history reopen and offline outbox persistence. Compile success and loopback do not prove physical LAN operation.

Manual Windows two-/three-PC:
- Both approved members can send private messages; a Wi-Fi guest cannot authenticate. Block TCP 42077, then restore it and verify retries without duplicates.
- Close the recipient and queue a message, restart the sender, then reconnect recipient. Verify Queued → Delivered → Seen. Seen only emitted when the appropriate conversation is active.
- Create group on a third approved PC; check independent delivery and seen states while one recipient is offline.
- Test Windows lock, fast user switching, disconnect and idle for five minutes; verify app relocks and peer goes offline.
- Test alert sound, taskbar flashing and unread count when another window is active. Test restart/readability and disk failure on non-sensitive disposable profiles. Verify invalid passphrase cannot open history.
- Confirm no file transfers, short code enrollment or shared directories are claimed in this preview.

## v0.3
Automated: authenticated TLS metadata/control, recipient identity rejection, duplicate control, 24-hour view deadline, no-overwrite destination, multi-segment resume, final hash verification, completion receipt, partial-only cleanup, original/completed file preservation, group recipient-specific offers, decline/unseen expiry, encrypted audit reopen.
Physical-PC acceptance tests: send tiny/empty/2 GB files to private/group recipients; verify no sender duplicate, no payload before accept, progress and interruption/resumption after Wi-Fi loss or restart, checksum mismatch after original changes, accept/decline/expiry separately, cancel mid-transfer and ensure only owned partial disappears, insufficient disk space, close/lock, guest with no member certificate, wrong recipient, audit CSV, and previous v0.2 messenger behavior. Use non-sensitive files; configured deadline is 24 hours after opening and 7 days if unseen. Test actual clocks, slow links and firewall.

## Shared folders (v0.4)
Automated protocol tests include TLS catalog, ACL-hidden shares, denied direct list, nested paths, traversal rejection, SHA-256 download, overwrite refusal, receipt audit, permission changes and stopping a share while retaining source and destination. On at least three PCs, enroll A/B/C into one office; A shares a test folder only with B. B browses nested folders and downloads a small/large file; C must see no share. A changes access to C; B must no longer access it. Test all-approved mode, guest Wi-Fi, disconnected/locked host, Windows firewall TCP 42079, empty and paginated directories, interrupted downloads, existing destinations and stop sharing. Verify no source files changed; check encrypted host audit and exported CSV. Test lock during a download and verify no completed file appears unless integrity verification already succeeded. Real multi-PC and adversarial filesystem tests remain required.
