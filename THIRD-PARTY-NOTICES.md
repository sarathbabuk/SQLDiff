# Third-party components

SQLDiff uses Microsoft DacFx, ScriptDom, SqlClient, WebView2, ASP.NET Core/.NET, React, Monaco Editor, Lucide, and their transitive dependencies. Exact versions and available license texts are collected by `scripts/component-inventory.py` from the locked NuGet/npm dependency graphs during release packaging.

Microsoft DacFx has Microsoft Software License Terms, including distributable-code conditions; it is not licensed under the same terms as every Microsoft open-source library. Review the license shipped in its NuGet package and ensure the product's approved end-user terms meet the applicable redistribution requirements. This document is an inventory guide, not a legal determination or grant of product rights.

Preserve the generated notices and license files with customer distributions. The release owner is responsible for reviewing missing notices and licensing the original SQLDiff code before sale.

The multi-provider preview also includes Npgsql (PostgreSQL License), MySqlConnector (MIT), MySqlCdc 4.0.1 (MIT), Microsoft.Data.Sqlite (MIT), SQLitePCLRaw (Apache-2.0), and the native SQLite runtime. Regenerate the component inventory from the updated lockfiles and review each package license before redistribution. MySqlCdc is packaged for future capture work; its incomplete SSL support prevents enabling MySQL change capture in this preview.
