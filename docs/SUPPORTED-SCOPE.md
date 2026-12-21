# Supported scope and validation matrix

Platform: Windows x64. Desktop: WebView2 Evergreen. Engine: Microsoft DacFx 170.5.96 with SqlClient 6.1.5 and ScriptDom 180.117.0. Credential protection is tied to the Windows account.

In scope: DacFx application-schema comparisons and selected-object deployments with dependency closure; schema-only DACPAC snapshots and offline comparisons through the CLI; supplemental existing-column data checks; deployment audit history and explicit recovery acknowledgment.

Out of scope: physical files/filegroups, database options, security principals/permissions/role membership, continuous data synchronization, table recreation, external migration contributors, arbitrary SQL execution through HTTP, automatic data recovery, remote hosting, central identity and multi-user approval services.

The integration suite covers new tables, computed columns, filtered/included indexes, check/default constraints, cascading foreign keys, views, functions, sequences, unselected-object preservation, identity-change rejection, source drift, script tampering, target confirmation, replay rejection, preflight blockers, audit tampering, and transaction rollback on a fixture failure.

Local SQL Express integration evidence applies only to the instance/build identified in the verification report. SQL Server versions, Azure SQL, managed instances, special collations, encrypted modules, CLR, temporal/ledger/memory-optimized tables, partitioned large databases, constrained-permission deployments, and disconnect/cancellation timing matrices must be separately qualified before claiming support for those workloads. DacFx's own capabilities do not substitute for product-level verification. Unsupported or unverified changes may be rejected; the application must not silently fall back to the retired handwritten deployment engine.

## Multi-provider internal preview

The new provider and offline migration subset, explicit blockers, qualification targets and one-EXE workflow are documented in [MULTI-PROVIDER-PREVIEW.md](MULTI-PROVIDER-PREVIEW.md). Those targets are not a claim of passed enterprise qualification.
