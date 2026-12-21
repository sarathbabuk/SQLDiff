# SQLDiff Desktop

SQL Server schema review and controlled deployment for Windows teams. This 2.0 release candidate uses Microsoft DacFx for schema comparison, dependency planning, deployment validation, and publishing.

## Workflow

1. Select source and target connections. Encryption is enabled and certificate validation is required by default. An exception for a trusted local development certificate must be selected explicitly.
2. Compare schemas, inspect object definitions, and choose the changes to include.
3. Generate a read-only deployment plan. Review any dependencies DacFx added. Plans expire after 15 minutes and can be used once.
4. Run preflight checks. Keep possible data loss blocked unless a reviewed change explicitly requires it. Table recreation remains disabled.
5. Type the exact target database name, acknowledge required risks, and execute.
6. Check the verified outcome in Deployment history. A failed, cancelled, or incompletely verified deployment requires inspecting the database and recording a review before another deployment to that target.

Saved projects retain connection references, filters, and selections. Workspace tabs restore at startup without restoring executable scripts. Remembered SQL passwords are protected for the current Windows account and never returned by the profile-list API. Monaco and its worker are bundled; the desktop UI does not need a public editor CDN.

## Scope and limitations

Application-schema objects supported by the installed DacFx engine are compared, including computed columns, indexes, constraints, routines, triggers, schemas, and sequences. Physical database files/filegroups, database options, users/logins, permissions, and role membership are outside this product's deployment scope. Reports list differences; they do not enumerate every identical object.

The release does not perform data synchronization, restore deleted data, rebuild tables, provide centralized SSO/RBAC, or act as a remote multi-user server. Operators use their Windows account and SQL Server permissions. A successful schema deployment does not prove application compatibility. See [supported scope](docs/SUPPORTED-SCOPE.md), [security](SECURITY.md), [operations](docs/OPERATIONS.md), and [release requirements](docs/RELEASE-READINESS.md).

## Build and verify

Use Windows x64, .NET 10 SDK, Node.js 22, and the WebView2 Evergreen runtime. Customer builds publish the .NET runtime with the application.

```powershell
dotnet restore SQLDiff.slnx --locked-mode
dotnet build SQLDiff.slnx -c Release --no-restore
$env:SQLDIFF_TEST_SERVER = '.\SQLEXPRESS' # dedicated local test instance only
dotnet test SQLDiff.Tests/SQLDiff.Tests.csproj -c Release --no-restore
```

Integration tests create and drop only randomly named `SQLDiff_IT_` databases; the configured account needs permission to create disposable databases. Missing SQLDIFF_TEST_SERVER causes those tests to be visibly skipped. Customer release packaging refuses skipped tests. The tests do not modify existing user databases.

## Automation and snapshots

`SQLDiff.Cli help` documents live comparisons, schema-only DACPAC snapshots, offline snapshot comparison, approved deployment, and audit export. Read connection strings from environment variables supplied by your secret manager. Compare exits 0 for equality, 2 for differences, and 1 for an error. Deployment requires an exact target approval and separate risk acknowledgment when required. Never store credentials in source control.

```powershell
SQLDiff.Cli compare --source-env SQLDIFF_SOURCE --target-env SQLDIFF_TARGET --output report.json
SQLDiff.Cli snapshot --source-env SQLDIFF_SOURCE --output baseline.dacpac
SQLDiff.Cli compare-snapshots --source-file baseline.dacpac --target-file later.dacpac --output drift.json
```

## Distribution

`scripts/New-Release.ps1 -InternalPreview` builds a clearly labeled unsigned preview. Customer release packaging additionally requires an explicitly selected publisher code-signing certificate, installed signing/installer tools, an approved EULA, and passing live database tests. This repository does not grant a commercial license or identify a vendor support SLA; those are release-owner decisions. Do not market the release candidate as certified or as having passed a security assessment it has not undergone.
