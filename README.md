# OfficeLink v0.4 — Shared office folders preview

Local-first office messenger and recipient-controlled file transfers, without a dedicated server.

**Development preview — do not use for sensitive data.** v0.4 adds permission-controlled, read-only office folders hosted directly on approved colleagues' PCs. v0.3 adds file offers, recipient-specific group offers, accept/decline, 24-hour download deadlines after opening an offer, 7-day unseen expiry, resumable authenticated transfers, automatic cleanup of application-owned incomplete files, and an encrypted persistent transfer log with CSV export. v0.2 private/group messaging, offline outbox and seen receipts remain available.

## Quick start (Windows)

1. From [GitHub Actions](https://github.com/geeameal/OfficeLink/actions), download the latest Windows preview artifact, unzip and run OfficeLink.exe. This is an unsigned standalone preview, not a signed installer. Or use .NET 10 SDK: `dotnet run --project src/OfficeLink.Desktop`.
2. Create the office and enroll approved colleagues with the existing in-person request/approval token flow; compare the administrator root fingerprint. All participants need v0.4 for shared folders. Prior profiles and messaging history remain compatible.
3. On a trusted private IPv4 LAN, allow OfficeLink as required by your office firewall: UDP 42076 presence, TCP 42077 messaging, TCP 42078 files, TCP 42079 shared folders. Both peers must be reachable and unlocked.
4. Select a colleague or fixed-roster group. Use Attach files or drag files onto the conversation. The original remains in place; only metadata and SHA-256 are queued, not a duplicate file.
5. Open File transfers. Selecting a new offer starts its 24-hour deadline. Accept and select a **new, nonexisting destination**. The recipient downloads directly from the original sender; each retry resumes from the owned incomplete file. SHA-256 must match before that incomplete file is renamed into the chosen destination.
6. Decline/cancel/expiry releases the sender reference and removes only tracked incomplete recipient files when the worker is running. The original, completed downloads and event records remain. Export audit CSV to a new filename when needed.

Large files are streamed in 16 MiB bounded segments with no fixed individual file-size cap. Disk space, path length, connectivity, the preview deadline and recipient consent constrain actual transfers. Zero-length files are supported. If the original changes or is removed, resend it. A peer cannot download another recipient's offer.

## Shared office folders

1. Click **My shared folders → Share a folder** and choose an existing local folder.
2. Give it an office-facing name and choose approved colleagues, or explicitly allow every approved member (including future members).
3. Colleagues open **Browse office folders**, select the online host, and load folders. They can navigate subdirectories and save a verified file copy to a new location. Opening a directory does not download its contents.
4. The owner can change permissions, stop sharing, view directory access/download history and export an unencrypted audit CSV. Originals and previously downloaded copies are never deleted by stopping a share.

This is a read-only peer-hosted directory, not a synced drive or cloud backup. The host must be online, unlocked and reachable; Windows lock or OfficeLink inactivity lock cancels access. Downloads stream directly with SHA-256 verification, without fixed individual file-size limits, subject to a two-hour session timeout and available disk space. Interrupted shared-folder copies restart from zero (private attachments retain their v0.3 resume feature). No automatic replication, write access, remote deletion, or centralized audit. A local OS user can still modify/delete the ordinary original files outside OfficeLink. The app cannot recall copies already downloaded.

Read [product requirements](docs/PRODUCT.md), [security boundaries](docs/SECURITY.md), and [manual tests](docs/TESTING.md). Writable/synchronized directories, short-code setup, signed installer, admin audit dashboard and production security review are future work.

License: MPL-2.0. Source: https://github.com/geeameal/OfficeLink.
