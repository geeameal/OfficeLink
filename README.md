# OfficeLink

Serverless, local-first office communication and intelligent file sharing.

**Development preview — not for production or sensitive office data.** The initial milestone demonstrates local office creation, manually approved device enrollment, a password-locked local identity and authenticated LAN presence. Messaging, file transfers, revocation, shared directories and installer UX are not yet implemented.

## Architecture

- No always-on server is required for enrolled peers to discover one another.
- Enrollment is supervised by an office administrator, whose signing key remains on their own device.
- Each enrollment binds a member name to an individual device signing key. Discovery packets are encrypted using an office-wide discovery key and signed by the member.
- The discovery proof-of-concept broadcasts only encrypted presence on UDP port 42076. It does not listen for files or expose directories.
- A local passphrase protects the serialized identity. This preview uses a 12+ character passphrase instead of a short PIN; Windows Hello, OS-session locking and multi-user profiles are planned.

## Run the development preview (Windows)

1. Install the .NET 10 SDK.
2. Run `dotnet run --project src/OfficeLink.Desktop`.
3. Create an office on the first PC. On another PC, create an enrollment request, copy it to the administrator, have the administrator confirm the member's real identity and approve it, and paste the approval back into the second PC. Transfer approvals privately and compare the displayed root fingerprint with the administrator in person.
4. Both PCs should be on the same IPv4 broadcast domain, with OfficeLink unlocked. If Windows requests firewall access, allow it on the trusted private office network only.
5. Lock the app to stop discovery. The peer list shows live announcements; offline users age out.

GitHub Actions builds a self-contained Windows x64 development executable. See the Actions tab for build status and artifacts.

## Roadmap

See [product requirements](docs/PRODUCT.md), [security boundaries](docs/SECURITY.md), and [manual test plan](docs/TESTING.md).

License: Mozilla Public License 2.0. Source: https://github.com/geeameal/OfficeLink.
