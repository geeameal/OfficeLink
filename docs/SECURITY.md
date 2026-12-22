# Security boundary (development preview)

Threat model: untrusted devices sharing the Wi-Fi, intercepted/replayed discovery traffic, stolen enrollment material, curious local users, and malicious office members.

Preview:
- P-256 administrator signatures certify the member's identity/key and office ID, with a 30-day membership validity.
- P-256 device signatures cover dated presence announcements. AES-256-GCM encrypts the announcement with a shared discovery key. Receivers check root signature, membership, expiry, office ID, sender signature and timestamp. The preview keeps the newest signed timestamp per member in memory, so repeated announcements cannot extend presence past their signed timestamp; a complete discovery replay cache remains planned; TLS separately authenticates each message connection.
- Approval is manually exchanged through a trusted private channel; root fingerprint must be compared in person. The approval contains a secret; never post it publicly. Possession alone does not confer the certified device signing key, but disclosure exposes presence confidentiality.
- Local profile encryption uses PBKDF2-SHA256 (600,000 iterations, random salt) and AES-GCM. Use strong, unique passphrases. The profile is stored under the current Windows user's LocalAppData.

v0.2 messaging:
- Mutual TLS 1.2/1.3 uses per-device keys; self-signed leaf certificates embed an office-root-signed membership. Both endpoints validate root, office ID, expiry and the member public key against the TLS certificate, plus expected recipient identity for outbound sessions. The shared discovery key is not a private-message key.
- Bounded 64 KiB frames, 8 simultaneous inbound connection slots, deadlines, durable acknowledgement, duplicate-message detection and per-recipient receipts. A receipt indicates that an authenticated endpoint accepted a frame/opened a conversation, not physical human identity or a human reading the text.
- Encrypted chat history under LocalAppData uses a separate PBKDF2-derived key and salt, AES-GCM, and atomic file replacement. Passphrase unlock is required, the app attempts to lock on Windows session lock/disconnect and five minutes of input inactivity, and clears the visible session. This is not secure memory erasure or protection against local privileged attackers. Test the session-lock behavior on real Windows PCs.
- Fixed-roster group conversations are ordinary independent TLS messages to each roster member. There is no central group administrator. A group member can disclose received content; office members can choose new rosters. Receipts are authenticated in transit but not standalone cryptographic audit proofs.
- Chat history has a preview size limit, and no centralized recovery/export or tamper-evident event history yet. Device clock differences can impact discovery and message ordering.

Not production-grade: no revocation/key rotation or renewal, no hardware-backed credentials, no secure PIN, no Windows Hello or shared-PC switching, no short invitation-code enrollment, no signed installer, and incomplete abuse controls. A locally privileged attacker, malware, a shared/unlocked session, or stolen passphrase remains a risk. Never deploy this proof-of-concept with sensitive content. Revocation must eventually use signed state and expiry with clear partition handling; private message/file keys must not be shared by office membership. Use established TLS APIs with identity verification; no custom private-message encryption scheme.
