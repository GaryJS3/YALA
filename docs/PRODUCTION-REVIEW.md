# YALA production readiness review

## Release decision

The self-hosted grocery workflow is ready for staging. Set the trusted proxy addresses, back up the existing volume, and verify the actual HTTPS origin and target phones before rollout. This review used disposable accounts, databases, and local Docker volumes. No live instance was changed.

## Findings and fixes

| Area | What changed |
| --- | --- |
| Build and dependencies | Repaired the broken UPCitemdb code and provider labels. Aligned the .NET 10 packages and EF tool at 10.0.16. Excluded local artifacts from container builds. |
| Reverse proxy | Reproduced an HTTP redirect after HTTPS login. YALA now accepts the forwarded scheme from loopback and explicitly configured immediate proxies. Set `YALA_TRUSTED_PROXIES` to the addresses the backend sees. |
| First visit and accounts | An empty installation opens setup. Restored reset-password controls, explicit household access when creating a user, account settings, and confirmation before deletion. Removed demo pages and redirected email-only screens for this local-account installation. |
| Shared shopping | Completed the offline editor and connected it to the list. Saves get an operation ID before transmission. Saved additions can be edited, checked, assigned, or removed before reconnecting. A server snapshot and its operation receipts reconcile the rows. |
| Data protection | Stale user headers are checked on API reads as well as replay. Invalid saved queues remain intact. Logout warns before discarding unsynced changes. Household selection and the current default are visible after switching. |
| Catalog and stores | Added an item detail shortcut to the list, confirmed removal of ad hoc entries, store ordering, preferred offers, and expandable price histories. Comma decimal prices no longer become hundreds of times larger. |
| Presentation | Fixed small and misaligned controls, invalid card backgrounds, dark-mode contrast, long labels, and overlapping click targets. Moved photo replacement out of the image viewer's hit area. |
| Barcode lookup | Distinguishes unavailable providers from an unknown product. Retains partial results and indicates missing sources. |

## Verification

- Passed 98 Release C# tests and 7 Node test entries. Regression coverage includes lost responses, dependent offline edits, household isolation, stale checks, malformed local queues, provider failures, and trusted and untrusted proxy addresses.
- Scanned all three NuGet projects including transitive packages. The configured sources reported no known vulnerable packages after the update.
- Built the production Docker image and validated Compose configuration. Exercised a read-only container with a writable data volume, temporary storage, dropped capabilities, and a local Caddy HTTPS proxy. Chrome trusted the temporary test certificate for the test session only.
- Tested first setup, login, logout, account creation, password reset, member login, deletion confirmation, catalog creation, aliases, store ordering and price updates, household switching, and list edits in Chrome. Inspected light and dark layouts at desktop and phone sizes. Checked the main routes at 320 CSS pixels for horizontal scrolling.
- Over HTTPS, verified that the identity and antiforgery cookies had Secure and HttpOnly flags. Uploaded an item photo, checked modal focus and Escape dismissal, saved an exact product with a manual barcode, then verified that the list rendered the uploaded image.
- Disconnected Chrome, added an item, increased its quantity, checked it, reloaded offline, and reconnected. The server returned one matching row with quantity two and the checked state intact. Cleared it and verified the list again.
- Replaced the container while keeping the test volume. Stopped it, archived the data and keys, restored to a new volume, and verified login, list quantities, and price history against the restored copy.

## Remaining checks

1. Confirm the production reverse proxy overwrites the forwarded scheme and that the configured address matches its connection to YALA. Verify login, logout, upload, and offline reload on the deployed hostname. Restrict backend access and complete first setup privately.
2. Test camera permission and barcode recognition on the phones in use. Scanner and provider tests use controlled inputs. External provider availability, actual camera hardware, and Safari storage eviction remain unverified.
3. Keep the pre-upgrade backup until the live list and photos are verified. The restore exercise used test data. No migration was added.
4. For large deployments, profile catalog queries, price history, and the growth of operation receipts with representative data. The review did not include a load test or an independent security assessment.
