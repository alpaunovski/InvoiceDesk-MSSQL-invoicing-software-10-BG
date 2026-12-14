# LocalDB payload

Download the SQL Server Express LocalDB installer (SqlLocalDB.msi, e.g., SQL Server 2022 Express LocalDB) from the official Microsoft download page and place it in this folder with the exact name `SqlLocalDB.msi`. The Inno Setup script bundles it and runs a silent install with `IACCEPTSQLLOCALDBLICENSETERMS=YES` when LocalDB is missing.

The target SQL Server must be at least as new as the server that created the backup. LocalDB 2022 cannot restore a SQL Server 2025 backup; install a compatible LocalDB version first.
