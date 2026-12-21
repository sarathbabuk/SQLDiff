# Multi-provider and migration internal preview

This branch adds PostgreSQL, MySQL and MariaDB connection/catalog adapters and a conservative same-engine comparison/deployment path. SQL Server keeps DacFx. This is an implementation preview, not enterprise qualification or a customer release.

## Available behavior

- **Schema diagram** reads either connection and draws tables/columns, PK/FK markers and declared relationships. It provides schema/table filters, keys-only and neighbor views, pan/zoom and portable SVG export. Composite FK column pairs and self-references are preserved. Export is limited to the displayed view (up to 60 tables); hidden or inaccessible references are reported rather than invented. No table rows are read or changed.

- Choose a provider and optional port on both connections and saved profiles. Existing profiles remain SQL Server. Password references are bound to provider, endpoint, database and authentication settings. TLS verifies the server identity by default.
- Compare tables and report database code for manual review. For PostgreSQL/MySQL/MariaDB, automatic deployment currently creates new supported tables only. Existing-table alterations, drops, routines and unsupported features are blocked. PostgreSQL uses transactional DDL; MySQL/MariaDB failures can leave committed objects and require audit review.
- Open **Database migration** for SQL Server -> MySQL or MySQL -> SQL Server. Load every source table, explicitly review target mappings, select Offline, assess, inspect generated SQL, create a plan, approve, then start its background worker. The target must be an empty dedicated database.
- Offline mode requires application writes paused from approval until cutover. Target access must remain exclusive. The tool verifies committed prefixes, source schema, full ordered row counts/checksums and target schema before cutover. The write-pause confirmation is an operator attestation, not a server-wide enforcement mechanism.
- The worker is the same EXE running under the same Windows account. Closing the desktop leaves the worker running. Sign-out/reboot stops it; relaunch, inspect the durable job, reconfirm the source pause/target reservation, Resume and Start. No Windows service is installed.
- Copy transactions include their target checkpoint. Pausing stops at a committed batch boundary. DDL interrupted between execution and its completion marker is not blindly replayed; an incomplete initialization or DDL step can require a fresh empty target. Abort retains target objects and source data for inspection.
- Data values are limited to 16 MiB each in this preview. Rows are bounded by 128 rows / approximately 8 MiB of buffered values per batch, with multi-row commands kept below SQL Server's parameter limit. A single row can exceed the batch byte target. Drivers can buffer incoming protocol packets; this is not a process-memory qualification claim.
- Numeric and NULL constant defaults are translated. Unsupported expressions, computed columns, check-expression translation, special indexes, text primary keys, collation-sensitive unique indexes, unsupported temporal/encoding conversions and other unqualified types block assessment. Compatible integer ranges generate target checks. Only SQL Server integer identity seed/increment 1/1 is mapped automatically; nonstandard MySQL identity increment/offset is blocked. Code objects remain manual work.
- Text conversion uses explicit binary collations. Review application comparison/sorting behavior and recreate/validate manual database code before releasing the migrated application.

## Not implemented / release blockers

Low-downtime execution is disabled. A CDC setting alone does not make a migration executable. The remaining implementation includes consistent snapshot/change-stream boundaries, SQL Server CDC reading, MySQL binlog event translation, durable ordered transaction replay, retention-gap recovery, and catch-up/cutover lag handling.

The pinned MySqlCdc 4.0.1 package documents incomplete SSL support. A verified encrypted replication transport and MySQL 8.4 protocol qualification are required before enabling that path. Never downgrade TLS as an automatic fallback.

PostgreSQL/MariaDB cross-engine migration, existing-target merge/conflict handling, active-active synchronization, managed-cloud qualification and unattended Windows-service hosting are deferred.

## Validation matrix

Qualification targets: SQL Server 2019/2022/2025, PostgreSQL 16/17/18, MySQL 8.4, MariaDB 10.11/11.4. These are test targets, not a passed support matrix. No new provider or migration direction is advertised as customer-qualified until live tests, restart/fault tests and representative up-to-100-GB workload evidence pass. No fixed downtime guarantee is made.

Dedicated provider fixtures accept JSON `ConnectionConfig` in Windows user/process environment variables `SQLDIFF_TEST_POSTGRESQL`, `SQLDIFF_TEST_MYSQL`, `SQLDIFF_TEST_MARIADB`, or saved-profile names/IDs in their `_PROFILE` counterparts. SQL Server also accepts `SQLDIFF_TEST_SQLSERVER` / `_PROFILE`, or the existing local `SQLDIFF_TEST_SERVER` setting. Accounts must create/drop randomly named `sqldiff_it_*` databases and have complete catalog visibility. Test payloads and credentials are never printed.

Run unit/security tests with `dotnet test SQLDiff.Tests/SQLDiff.Tests.csproj`. Set `SQLDIFF_TEST_SERVER` for the disposable SQL Server integration fixtures. Live PostgreSQL/MySQL/MariaDB environments must be supplied separately; absence must be reported as untested rather than passed.

## CLI and one-EXE use

The existing development CLI accepts `--source-provider` / `--target-provider` (`SqlServer`, `PostgreSql`, `MySql`, `MariaDb`) on compare/deploy. Environment variables contain provider-native connection strings. DACPAC snapshots remain SQL Server only.

The single desktop EXE exposes migration commands without a window:

```powershell
.\SQLDiff.Desktop.exe --cli migration help --output migration-help.txt
.\SQLDiff.Desktop.exe --cli migration assess --request-env SQLDIFF_MIGRATION_REQUEST --output assessment.json
.\SQLDiff.Desktop.exe --cli migration plan --request-env SQLDIFF_MIGRATION_REQUEST --output plan.json
.\SQLDiff.Desktop.exe --cli migration approve --id PLAN_ID --approval-env SQLDIFF_MIGRATION_APPROVAL --output job.json
.\SQLDiff.Desktop.exe --worker --job JOB_ID
.\SQLDiff.Desktop.exe --cli migration status --id JOB_ID --output status.json
```

Request JSON contains `source`, `target`, `mode`, `mappings` and `acceptManualCodeConversion`. Each mapping contains `sourceSchema`, `sourceTable`, `targetSchema`, `targetTable`. Approval JSON contains `planHash`, `targetDatabaseConfirmation`, `acknowledgeRisk`, `sourceWritesPaused`, `targetExclusive`. Secrets belong in protected saved profiles or process environment, never command-line arguments. Output paths must be new files. Job/status output never returns connection passwords.

Use `scripts/Publish-SingleExe.ps1 -InternalPreview` to build a distribution folder containing just the EXE; test and self-test evidence goes into a separate verification folder. Runtime/driver extraction and per-user state still occur on disk. WebView2 remains a prerequisite. The preview publisher deliberately refuses customer-release mode until outstanding implementation and qualification are complete. Trusted signing, EULA, support/security contacts and independent review remain release gates.

The EXE embeds available dependency notices, license files and the locked component inventory. Use the **Licenses** button or `SQLDiff.Desktop.exe --licenses --output NEW_NOTICES.zip` to export them without additional distribution files.

Diagram metadata uses a separate minimal reader. Database-wide VIEW DEFINITION is not mandatory for diagram generation; visible-object limitations are reported. Deployment/migration catalog checks remain unchanged. Diagnostic responses expose safe categories/stages/codes/references only, not raw SQL-driver messages or credentials.
