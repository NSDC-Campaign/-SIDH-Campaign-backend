/*
    Server-side HTML form architecture.

    - Forms: metadata for HTML templates stored under wwwroot/forms (never in SQL).
    - Campaigns: reference a FormId.
    - FormResponses becomes a submission HEADER; per-field values move to the new
      FormResponseDetails table (EAV — no schema change per form).

    Database-first project (no EF migrations) — run once. Idempotent.
*/

------------------------------------------------------------------- Forms metadata
IF COL_LENGTH('dbo.Forms', 'Description') IS NULL
    ALTER TABLE dbo.Forms ADD Description NVARCHAR(500) NULL;
GO
IF COL_LENGTH('dbo.Forms', 'Version') IS NULL
    ALTER TABLE dbo.Forms ADD Version NVARCHAR(20) NULL;
GO
IF COL_LENGTH('dbo.Forms', 'HtmlFile') IS NULL
    ALTER TABLE dbo.Forms ADD HtmlFile NVARCHAR(260) NULL;
GO
IF COL_LENGTH('dbo.Forms', 'IsActive') IS NULL
    ALTER TABLE dbo.Forms ADD IsActive BIT NOT NULL CONSTRAINT DF_Forms_IsActive DEFAULT (1);
GO
IF COL_LENGTH('dbo.Forms', 'CreatedDate') IS NULL
    ALTER TABLE dbo.Forms ADD CreatedDate DATETIME2 NOT NULL CONSTRAINT DF_Forms_CreatedDate DEFAULT (sysutcdatetime());
GO
IF COL_LENGTH('dbo.Forms', 'CreatedBy') IS NULL
    ALTER TABLE dbo.Forms ADD CreatedBy INT NULL;
GO

------------------------------------------------------------------- Campaign -> Form
IF COL_LENGTH('dbo.Campaigns', 'FormId') IS NULL
    ALTER TABLE dbo.Campaigns ADD FormId INT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Campaigns_Forms')
    ALTER TABLE dbo.Campaigns ADD CONSTRAINT FK_Campaigns_Forms
        FOREIGN KEY (FormId) REFERENCES dbo.Forms (FormId);
GO

------------------------------------------------------------------- FormResponses -> header
IF COL_LENGTH('dbo.FormResponses', 'FormId') IS NULL
    ALTER TABLE dbo.FormResponses ADD FormId INT NULL;
GO
IF COL_LENGTH('dbo.FormResponses', 'Token') IS NULL
    ALTER TABLE dbo.FormResponses ADD Token NVARCHAR(200) NULL;
GO
IF COL_LENGTH('dbo.FormResponses', 'IpAddress') IS NULL
    ALTER TABLE dbo.FormResponses ADD IpAddress NVARCHAR(64) NULL;
GO
IF COL_LENGTH('dbo.FormResponses', 'UserAgent') IS NULL
    ALTER TABLE dbo.FormResponses ADD UserAgent NVARCHAR(512) NULL;
GO
-- Legacy per-field columns are no longer used by the header; make them nullable.
IF COL_LENGTH('dbo.FormResponses', 'FieldName') IS NOT NULL
    ALTER TABLE dbo.FormResponses ALTER COLUMN FieldName NVARCHAR(100) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_FormResponses_Forms')
    ALTER TABLE dbo.FormResponses ADD CONSTRAINT FK_FormResponses_Forms
        FOREIGN KEY (FormId) REFERENCES dbo.Forms (FormId);
GO

------------------------------------------------------------------- FormResponseDetails
IF OBJECT_ID('dbo.FormResponseDetails', 'U') IS NULL
    CREATE TABLE dbo.FormResponseDetails
    (
        FormResponseDetailId BIGINT IDENTITY (1, 1) NOT NULL
            CONSTRAINT PK_FormResponseDetails PRIMARY KEY,
        ResponseId BIGINT NOT NULL,
        FieldName NVARCHAR(100) NOT NULL,
        FieldValue NVARCHAR(MAX) NULL,
        CONSTRAINT FK_FormResponseDetails_FormResponses
            FOREIGN KEY (ResponseId) REFERENCES dbo.FormResponses (ResponseId) ON DELETE CASCADE
    );
GO
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_FormResponseDetails_ResponseId'
      AND object_id = OBJECT_ID('dbo.FormResponseDetails'))
    CREATE INDEX IX_FormResponseDetails_ResponseId
        ON dbo.FormResponseDetails (ResponseId);
GO
