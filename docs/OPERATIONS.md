# Operator guide

## Before deployment

Use a least-privileged database account appropriate to the task, confirm which server/database is the target, take an approved backup when required, and test representative changes on staging. Preflight counts may scan large tables and take locks. Schedule checks and deployments within the database's operational policy. No benchmark or zero-downtime guarantee is implied.

## Application data

Profiles, projects, protected keys, and audit history are under `%APPDATA%\SQLDiff`. WebView2 browser data is under `%LOCALAPPDATA%\SQLDiff\WebView2`. Do not copy protected credential stores between Windows accounts and expect passwords to decrypt. Back up application data using your organization's protected backup process. Schema snapshots and exported reports may disclose proprietary structure; handle them accordingly.

## Failure, cancellation, or crash

1. Preserve the deployment plan identifier, script hash, audit directory, and database backups.
2. Check the database's actual state and whether a transaction or another deployment is still active. Do not assume a network error means nothing was applied.
3. Repair or restore using an approved DBA procedure. Schema reversal cannot recover deleted data.
4. Use Deployment history to record the reviewed state and recovery action. Exact database confirmation and a substantive review note are required. The note is an acknowledgment, not an automated database verification.
5. Recompare and create a new plan before retrying. Used plans cannot be replayed.

If audit integrity fails, preserve the directory and recover it from an independently trusted backup. Do not delete audit files simply to re-enable deployment. A crash between log flush and integrity-anchor replacement fails closed and requires this recovery procedure.

## Upgrade and removal

Close the application and finish/review active migrations before replacing binaries. Use a signed release from the approved publisher and verify the signature. Upgrade in place using the installer; restore application data from a backup only through the same Windows account and your organization's recovery process. The installer intentionally does not erase credential/audit data during uninstall. Secure data removal is an operator decision.

The CLI and desktop share the current account's audit history. CLI output uses nonzero exit status for failed or incomplete operations. Audit review acknowledgments are entered through the desktop history dialog.
