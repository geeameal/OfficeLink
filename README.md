# OfficeLink v0.3 — Intelligent file sharing preview

Local-first office messenger and recipient-controlled file transfers, without a dedicated server.

**Development preview — do not use for sensitive data.** v0.3 adds file offers, recipient-specific group offers, accept/decline, 24-hour download deadlines after opening an offer, 7-day unseen expiry, resumable authenticated transfers, automatic cleanup of application-owned incomplete files, and an encrypted persistent transfer log with CSV export. v0.2 private/group messaging, offline outbox and seen receipts remain available.

## Quick start (Windows)

1. From [GitHub Actions](https://github.com/geeameal/OfficeLink/actions), download the latest Windows preview artifact, unzip and run OfficeLink.exe. This is an unsigned standalone preview, not a signed installer. Or use .NET 10 SDK: `dotnet run --project src/OfficeLink.Desktop`.
2. Create the office and enroll approved colleagues with the existing in-person request/approval token flow; compare the administrator root fingerprint. All participants need v0.3 for file transfer. Prior profiles and messaging history remain compatible.
3. On a trusted private IPv4 LAN, allow OfficeLink as required by your office firewall: UDP 42076 presence, TCP 42077 messaging, TCP 42078 files. Both peers must be reachable and unlocked.
4. Select a colleague or fixed-roster group. Use Attach files or drag files onto the conversation. The original remains in place; only metadata and SHA-256 are queued, not a duplicate file.
5. Open File transfers. Selecting a new offer starts its 24-hour deadline. Accept and select a **new, nonexisting destination**. The recipient downloads directly from the original sender; each retry resumes from the owned incomplete file. SHA-256 must match before that incomplete file is renamed into the chosen destination.
6. Decline/cancel/expiry releases the sender reference and removes only tracked incomplete recipient files when the worker is running. The original, completed downloads and event records remain. Export audit CSV to a new filename when needed.

Large files are streamed in 16 MiB bounded segments with no fixed individual file-size cap. Disk space, path length, connectivity, the preview deadline and recipient consent constrain actual transfers. Zero-length files are supported. If the original changes or is removed, resend it. A peer cannot download another recipient's offer.

Read [product requirements](docs/PRODUCT.md), [security boundaries](docs/SECURITY.md), and [manual tests](docs/TESTING.md). Shared directories, short-code setup, signed installer, admin audit dashboard and production security review are future work.

License: MPL-2.0. Source: https://github.com/geeameal/OfficeLink.
