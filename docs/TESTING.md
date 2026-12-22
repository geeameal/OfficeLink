# Verification

Automated: run `dotnet run --project tests/OfficeLink.Core.Tests`. Negative tests cover wrong office key, modified packets, forged member signature, wrong root, stale presence, and approval bound to the requesting key. These are protocol tests, not a security audit.

Manual Windows tests:
- Create two profiles on distinct PCs, approve the second via the request/approval flow, compare the office root fingerprint and verify mutual discovery within 10 seconds.
- Close/lock one app; verify the other removes it after about 15 seconds. Unlock again.
- Try a non-member on the same Wi-Fi; it must not be shown as a valid peer. Try another office; neither office should display the other.
- Restart the app; verify local unlock requires the correct passphrase. Check incorrect approval and access on an untrusted network.
- Test private firewall, guest isolation, clock drift, disconnected network, and invalid UDP traffic.
- No sensitive data during preview tests. Files and messaging are not implemented.
