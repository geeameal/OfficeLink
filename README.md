# OfficeLink v0.2 — Messenger development preview

Serverless, local-first office communication and intelligent file sharing.

**Do not deploy this preview with sensitive data.** v0.2 adds private and fixed-roster group messages, independently authenticated TLS sessions, encrypted persistent conversation history and an offline outbox, recipient-specific delivery/read receipts, online/last-seen directory, unread counters and alert sound/taskbar flash, and basic Windows session/idle locking. The short-code enrollment UX, file offers, shared directories, revocation and production-grade identity management remain planned.

## Quick start on Windows

1. Download the preview artifact from [GitHub Actions](https://github.com/geeameal/OfficeLink/actions), unzip it and start OfficeLink.exe (unsigned development executable). Alternatively install the .NET 10 SDK and run `dotnet run --project src/OfficeLink.Desktop`.
2. On a first machine select Create office. On a colleague's machine select Join office, generate a request and exchange the request and private approval with the administrator in person. Compare the full office fingerprint before accepting an approval. Keep approval material private.
3. Connect both unlocked PCs to the same trusted local IPv4 network. If Windows asks, allow OfficeLink on the trusted private network only. UDP 42076 discovers approved colleagues; TCP 42077 connects to them directly with mutual TLS. Guest devices cannot authenticate without a signed device membership.
4. Select a colleague, write a message and select Send. Select New group to start a fixed-roster conversation with 2–31 colleagues. Messages remain queued until each intended device returns a successful durable acknowledgement. Open a conversation to generate seen receipts while the app is active.
5. Lock the app when leaving; the preview also locks on Windows session lock/disconnect or after five minutes of Windows input inactivity. Keep the app unlocked only while actively using it. Offline delivery requires both peers reachable and unlocked.

Existing v0.1 enrollment profiles remain compatible; all peers need v0.2 for chat. No centralized server/account required. One profile per Windows account; shared-PC multi-profile and Windows Hello are future work.

## Architecture

Encrypted and office-certified UDP presence, direct mutually authenticated TLS over TCP, local encrypted history and outbox with atomic replacement. See [requirements](docs/PRODUCT.md), [security boundaries](docs/SECURITY.md) and [test plan](docs/TESTING.md).

License: Mozilla Public License 2.0. Source: https://github.com/geeameal/OfficeLink.
