# Product requirements

## Goal
A lightweight Windows office network, without a dedicated server, mandatory cloud account or internet connection. Ordinary employees should install an executable, enroll once, and reconnect automatically to approved colleagues.

## Requirements agreed
- Admin creates office, approves employees and devices. Guest Wi-Fi access alone confers no membership.
- Authenticate employees separately from computers; Windows Hello with secure fallback, auto-lock, distinct local user profiles, no sensitive data on lock screen.
- Private and group messages with sent, delivered and seen receipts; local durable outbox.
- Sender queues a file reference while recipient is offline, with no unnecessary persistent sender-side duplicate. If the original changes or vanishes, cancel/request resend. Never delete originals.
- Deliver metadata only before recipient consent; start 24-hour acceptance/download period when recipient sees the attachment. Add an unseen timeout (proposed 7 days, configurable).
- Transfer accepted files in bounded chunks, resume interrupted transfers, verify full SHA-256, atomically move verified result to chosen recipient location. Clear only managed staging data after completion, decline or expiry. Do not claim deletion outside OfficeLink.
- Log transfer ID, sender and recipient identities/devices, filename, size, checksum, UTC sent/delivered/seen/accepted/start/completed/declined/failed/expired/deleted events (record actor and cause). Distinguish local actions from signed peer receipts. Signed, tamper-evident local logs; synchronize relevant receipts and export without retaining the attachment. No claim of guaranteed history after all copies are lost.
- Optional permission-based shared directories, later replication to opted-in PCs with quota, versions and conflict handling.
- Optional dedicated relay/storage is a future capability, not a prerequisite.

## Milestones
1. Development preview: Windows shell, enrollment/identity, encrypted and signed peer discovery, automated build and core tests.
2. Secure onboarding UX: short-lived single-use invitation negotiation, authenticated challenge-response peer sessions, per-user OS-backed credential storage, attempt limits and lock events, revocation + group key rotation, multi-profile support.
3. TLS authenticated private messages, group membership, persistent SQLite outbox and signed receipts.
4. Streaming file offers/decisions, expiry/cleanup, resumable transfers, audit export, quota and storage safeguards.
5. Shared folder permissions and reliable access, optional replication.
6. Signed installer, updates, usability, threat review and two-device acceptance tests.

## Constraints
Offline delivery cannot progress until both relevant peers are reachable, unless a future authorized relay stores data. Guest isolation/VLANs can block discovery. Logs are not a centralized immutable audit ledger. Real office deployment requires security review and user acceptance tests.

## v0.2 implementation note
Native messenger, fixed-roster group fanout, local encrypted history/outbox, per-recipient acknowledgements/read state and basic session locking implemented for development preview. Uses encrypted JSON snapshots with a preview size cap; planned SQLite, signed audit receipts, enrollment codes and security hardening are separate milestones.

## v0.3 implementation note
File offers have distinct UUIDs per recipient. They use a separate file transfer centre; payload starts only on explicit acceptance. Resume uses bounded 16 MiB authenticated segments and the owned partial length. Receiver chooses a destination, no overwrite, verifies SHA-256, retains completed files. Local audit CSV records authenticated endpoints and timestamps. No arbitrary individual file cap; deadline and disk space apply. Shared directories and short-code enrollment remain separate milestones.

## v0.4: read-only shared office folders

- Each approved user may share an existing local directory under an office-facing label; default permissions are explicit selected members, with an optional all-approved-members policy.
- Authenticating to the same office is necessary but not sufficient for selected-member shares. Catalogs and file requests are evaluated against the current owner-defined ACL.
- Browse while the host is online/unlocked. Directory listing is metadata-only; download a copy explicitly to a new filename. No background copying or sync.
- Owner can edit ACLs or stop sharing, independently of files and local encrypted audit events. The audit records directory views, download starts, bytes served and authenticated recipient-reported hash receipts. A receipt is a peer report, not proof of future retention.
- No remote writes, deletion, replication, central audit, offline folder browsing or guaranteed transfer availability. Interrupted directory downloads restart; private file offers still support resume.
