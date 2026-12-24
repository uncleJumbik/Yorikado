# Yorikado roadmap

[Подробный план на русском](roadmap.ru.md) · [Try the current demo](../README.md#try-it) · [Contributing](../CONTRIBUTING.md)

**Proposal for 0.4 through 1.0.** The first supported deployment will target one gaming café with 5–10 Windows stations, one front desk and a local server. The venue keeps its current point of sale. The team will test each stage against a real shift before expanding.

## Local milestone

[Station 07 in 0.4](station-07.md) runs the desk and guest views in two browser tabs on one computer. A one-time code starts a visit. The loopback server saves the visit, deadline and operation receipts together. The [0.5 WPF client](station-wpf.md) connects only with the explicit station flag. The offline demo remains independent. [Version 0.6](operator.md) adds sign-in for one local operator. [Version 0.6.1](two-stations.md) pairs two WPF windows with separate local profiles. Device enrollment, individual staff accounts and networking remain future work.

| Stage | Deliverable | How to accept it |
| --- | --- | --- |
| 0.3.x | Reproducible portable demo | Test the extracted executable on clean Windows. Demo and screenshot modes cannot launch external applications, even with local mappings. |
| 0.4 | One laptop, two views | The desk and client agree on the end time across restarts. Two concurrent requests can redeem the same code only once. |
| 0.5 | Local Windows guest | The desk issues time. WPF redeems the code and recovers after a restart with the same end time. |
| 0.6 | Operator sign-in | The guest cannot issue, extend or end visits. Logout and restart revoke desk access and keep the guest deadline. |
| 0.6.1 | Two WPF clients on loopback | Station credentials only authorize the matching station. Both visits survive a restart and keep independent deadlines. |
| 0.6.2 | [Test pricing](pricing.md) | Confirmed amounts retain the quoted rate. Rejected and retried operations create no duplicates. |
| 0.6.3 | [Local shift report](shifts.md) | Confirmed issues and extensions match the station histories. Closing a shift and restarting the server preserve both guest deadlines. |
| 0.6.4 | [Offline recovery](backup.md) | Verify a backup and restore visits, deadlines, rates and shifts into a new local directory with fresh credentials. Existing directories remain untouched. |
| 0.6.5 | [Five-station rehearsal](rehearsal.md) | Two WPF windows and three HTTP clients on one PC keep distinct deadlines, reconcile a shift and recover from a local backup. |
| 0.6.6 | [Connected launcher](APPLICATIONS.txt) | Per-station local EXE lists. WPF confirms the current guest visit on each click. Only a harmless test probe is exercised. |
| 0.6.7-preview.1 | [One-click demo](portable-rc.md) | Check contents, notices and bundled runtimes in a fresh external directory. Exercise demo, two guests and a separate recovery. A clean Windows machine remains a separate test. |
| Later | A local network with two stations | Staff roles, device enrollment and revocation, reconnect and recovery work across separate computers. |
| Later | A real game session | Check launch, return, time warnings, account isolation and cleanup on five games selected with the venue. Failed cleanup keeps a station out of service. |
| 0.7 | A complete shift in a test room | Staff can resolve calls, fulfill orders, reconcile external sales, hand over open visits, restore backups and roll back an update. |
| 0.8 | Supervised pilot | Run alongside existing records for two shifts on two PCs, then expand to five and finally ten. |
| 0.9 | Repeatable deployment | A second operator can install, update and recover a clean system from the documentation. |
| 1.0 | Supported single-site release | Publish the tested configurations, limitations, migration steps and incident procedures. Repeat the acceptance tests on the release build. |

## Design commitments

- Keep the standalone WPF demo. Add a service interface so the same UI can use a local simulation or a real club server. A disconnected club client must never fall back to demo credentials.
- Start with one ASP.NET Core deployment for the API, staff console and SignalR notifications. The server alone owns a local SQLite database. Reconcile from a versioned snapshot after a disconnect.
- Use server time for visit deadlines. During a network outage allow only previously confirmed time on the running station. Require server confirmation for new visits, orders and extensions. An offline restart requires reconciliation before reuse.
- Store command IDs and results across restarts. Test losing the response after a commit and retrying 20 times. Only one order or extension may be recorded. Tie each external sale to a unique reference.
- Keep the guest app unprivileged. Use a separate station component for approved actions and cleanup. Validate the [Windows deployment model](https://learn.microsoft.com/windows/configuration/kiosk/) and [game availability](https://partner.steamgames.com/doc/sitelicense/licensees/faq) with the pilot venue.

## What makes a useful fork

1. **Portable release.** Share one packaging script between local builds and CI. Include licenses, a startup guide and checksums. Link the release and a short recording from both READMEs.
2. **Themes.** Ship two editable club examples, a versioned JSON schema and a preview command. Private paths and credentials stay outside distributable themes. Aim for a first custom club in 15 minutes without editing C#.
3. **Integrations.** Provide a documented API, a sample staff-call adapter and a ten-station simulator with a disconnect switch. Contributors can test integrations without a room full of gaming PCs.
4. **First contributions.** Start with catalog validation, a second theme and a locale completeness check. Track usable forks, external contributions and working installations alongside stars.

## Pilot targets

Aim for 100 completed visits and seven consecutive reconciled shifts. At least 95% of status updates should reach both views within two seconds on a healthy local network. Two operators should complete a shift and recover from a simulated failure without a developer. These are proposed targets.

Stop expansion if a guest inherits another guest's account, a station is assigned twice, paid time disappears, a sale cannot be reconciled or rollback fails. Return affected stations to the venue's existing process and rerun acceptance tests after the fix.

The first release leaves online payments, a stored-value wallet, reservations, loyalty programs and multi-site management for future evaluation.
