# Security boundary (development preview)

Threat model: untrusted devices sharing the Wi-Fi, intercepted/replayed discovery traffic, stolen enrollment material, curious local users, and malicious office members.

Preview:
- P-256 administrator signatures certify the member's identity/key and office ID, with a 30-day membership validity.
- P-256 device signatures cover dated presence announcements. AES-256-GCM encrypts the announcement with a shared discovery key. Receivers check root signature, membership, expiry, office ID, sender signature and timestamp. The preview keeps the newest signed timestamp per member in memory, so repeated announcements cannot extend presence past their signed timestamp; a complete replay cache and challenge-response sessions remain planned.
- Approval is manually exchanged through a trusted private channel; root fingerprint must be compared in person. The approval contains a secret; never post it publicly. Possession alone does not confer the certified device signing key, but disclosure exposes presence confidentiality.
- Local profile encryption uses PBKDF2-SHA256 (600,000 iterations, random salt) and AES-GCM. Use strong, unique passphrases. The profile is stored under the current Windows user's LocalAppData.

Not production-grade: no revocation/key rotation or renewal, no automatic Windows lock integration, no key hardware backing, no secure PIN or shared-PC switching, no TLS private chat yet, no malicious-member rate limiting, no signed installer. A locally privileged attacker, malware, a shared/unlocked session, or stolen passphrase remains a risk. Never deploy this proof-of-concept with sensitive content. Revocation must eventually use signed state and expiry with clear partition handling; private message/file keys must not be shared by office membership. Use established TLS APIs with identity verification; no custom private-message encryption scheme.
