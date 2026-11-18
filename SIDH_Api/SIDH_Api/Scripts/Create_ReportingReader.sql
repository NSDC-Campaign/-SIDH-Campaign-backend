/*
    Create the read-only database login that Power BI uses
    ------------------------------------------------------------------
    The login can SELECT from the schema "reporting" and nothing else: it cannot read the application's own tables, and
    it cannot change anything. Run Scripts/2026-10-25_ReportingViews.sql first.

    The password is NOT in this file. Supply it when running (it is never stored in the repository), for example:

        sqlcmd -S <server> -d <database> -U <admin> -P <admin password> -I -b -v ReaderPassword="<a long random password>" -i Scripts/Create_ReportingReader.sql

    Keep the password for the Power BI dataset credentials (Docs/PowerBI-Setup.md). Running it again resets the password.
    Azure SQL Database: creates a contained database user. SQL Server / LocalDB: creates a login and a user.
*/
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
GO

IF N'$(ReaderPassword)' IN (N'', N'$' + N'(ReaderPassword)')
BEGIN
    RAISERROR (N'Supply the password: -v ReaderPassword="..."  (nothing was changed).', 16, 1);
    SET NOEXEC ON;
END
GO

IF CHARINDEX(NCHAR(39), N'$(ReaderPassword)') > 0 OR CHARINDEX(NCHAR(34), N'$(ReaderPassword)') > 0
BEGIN
    RAISERROR (N'The password must not contain quote characters (nothing was changed).', 16, 1);
    SET NOEXEC ON;
END
GO

IF LEN(N'$(ReaderPassword)') < 16
BEGIN
    RAISERROR (N'The password must be at least 16 characters (nothing was changed).', 16, 1);
    SET NOEXEC ON;
END
GO

IF SCHEMA_ID(N'reporting') IS NULL
BEGIN
    RAISERROR (N'Run Scripts/2026-10-25_ReportingViews.sql first (nothing was changed).', 16, 1);
    SET NOEXEC ON;
END
GO

DECLARE @isAzureDb BIT = CASE WHEN CONVERT(INT, SERVERPROPERTY('EngineEdition')) = 5 THEN 1 ELSE 0 END;

IF @isAzureDb = 1
BEGIN
    IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'pbi_reader')
        EXEC (N'CREATE USER pbi_reader WITH PASSWORD = N''$(ReaderPassword)'';');
    ELSE
        EXEC (N'ALTER USER pbi_reader WITH PASSWORD = N''$(ReaderPassword)'';');
END
ELSE
BEGIN
    IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'pbi_reader')
        EXEC (N'CREATE LOGIN pbi_reader WITH PASSWORD = N''$(ReaderPassword)'', CHECK_POLICY = OFF;');
    ELSE
        EXEC (N'ALTER LOGIN pbi_reader WITH PASSWORD = N''$(ReaderPassword)'';');

    IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'pbi_reader')
        EXEC (N'CREATE USER pbi_reader FOR LOGIN pbi_reader;');
END

-- Read-only on the reporting schema and nothing else.
GRANT SELECT ON SCHEMA::reporting TO pbi_reader;
-- The views read the application's tables. Because the schemas share an owner (dbo), the reader needs no right on them,
-- and an explicit DENY keeps it that way even if someone grants a broad role later.
DENY SELECT, INSERT, UPDATE, DELETE, EXECUTE ON SCHEMA::dbo TO pbi_reader;

PRINT N'pbi_reader can read the reporting schema only.';
GO

SET NOEXEC OFF;
GO
