/*
    Aligns the existing keyless [Refreshtoken] table with the updated EF entity.
    The scaffolded table only had: UserId, TokenId, RefreshToken, IsActive.
    Run this ONCE against the SIDH database before starting the API.
*/

-- 1. Primary key (identity)
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Refreshtoken') AND name = 'RefreshTokenId')
BEGIN
    ALTER TABLE dbo.Refreshtoken ADD RefreshTokenId INT IDENTITY(1,1) NOT NULL;
    ALTER TABLE dbo.Refreshtoken ADD CONSTRAINT PK_Refreshtoken PRIMARY KEY (RefreshTokenId);
END
GO

-- 2. Expiry + audit columns
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Refreshtoken') AND name = 'ExpiresAt')
    ALTER TABLE dbo.Refreshtoken ADD ExpiresAt DATETIME2 NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Refreshtoken') AND name = 'CreatedAt')
    ALTER TABLE dbo.Refreshtoken
        ADD CreatedAt DATETIME2 NOT NULL
        CONSTRAINT DF_Refreshtoken_CreatedAt DEFAULT (SYSUTCDATETIME());
GO

-- 3. Make sure the token columns are wide enough for the generated values
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Refreshtoken') AND name = 'RefreshToken')
    ALTER TABLE dbo.Refreshtoken ALTER COLUMN RefreshToken NVARCHAR(500) NULL;
GO

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Refreshtoken') AND name = 'TokenId')
    ALTER TABLE dbo.Refreshtoken ALTER COLUMN TokenId NVARCHAR(100) NULL;
GO

-- 4. Lookup index used when validating/rotating refresh tokens
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Refreshtoken_RefreshToken' AND object_id = OBJECT_ID('dbo.Refreshtoken'))
    CREATE INDEX IX_Refreshtoken_RefreshToken ON dbo.Refreshtoken (RefreshToken);
GO
