/*
    2026-08-21  Ozonetel bulk-upload integration
    ------------------------------------------------------------------
    Ozonetel now runs all communication (SMS / WhatsApp / IVRS / agent
    calling) on their own platform. This application pushes candidate
    data — phone number plus the two personalized form URLs — into a
    pre-created Ozonetel outbound campaign via their AddCampaignBulkDataV4
    API, and records the outcome of each push.

    Adds:
      Campaigns.OzonetelCampaignName  the Ozonetel-side outbound campaign
                                      that receives this campaign's data
      OzonetelUploads                 one row per bulk push; starts as
                                      'Queued' (their API is asynchronous)
                                      and is completed by their callback

    No candidate PII is introduced: phone numbers are resolved live from
    SIDH at push time and are never written here.

    Idempotent: safe to run repeatedly.
*/

------------------------------------------------------- Campaigns column
IF COL_LENGTH('dbo.Campaigns', 'OzonetelCampaignName') IS NULL
BEGIN
    ALTER TABLE dbo.Campaigns ADD OzonetelCampaignName NVARCHAR(200) NULL;
END
GO

------------------------------------------------------- OzonetelUploads
IF OBJECT_ID('dbo.OzonetelUploads', 'U') IS NULL
    CREATE TABLE dbo.OzonetelUploads
    (
        UploadId BIGINT IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_OzonetelUploads PRIMARY KEY,
        CampaignId INT NOT NULL,
        OzonetelCampaignName NVARCHAR(200) NOT NULL,
        TransactionId NVARCHAR(100) NULL,
        Status NVARCHAR(30) NOT NULL CONSTRAINT DF_OzonetelUploads_Status DEFAULT ('Queued'),
        TotalRows INT NOT NULL CONSTRAINT DF_OzonetelUploads_TotalRows DEFAULT (0),
        NumbersProcessed INT NULL,
        NumbersNotProcessed INT NULL,
        FailedFilePath NVARCHAR(1000) NULL,
        ErrorMessage NVARCHAR(1000) NULL,
        CreatedDate DATETIME2 NOT NULL CONSTRAINT DF_OzonetelUploads_CreatedDate DEFAULT (SYSUTCDATETIME()),
        CompletedDate DATETIME2 NULL,
        CreatedBy INT NULL,
        CONSTRAINT FK_OzonetelUploads_Campaigns
            FOREIGN KEY (CampaignId) REFERENCES dbo.Campaigns (CampaignId)
    );
GO

-- Their callback reports against the transaction id, so it is the lookup key.
IF NOT EXISTS (SELECT 1 FROM sys.indexes
    WHERE name = 'IX_OzonetelUploads_TransactionId'
      AND object_id = OBJECT_ID('dbo.OzonetelUploads'))
    CREATE INDEX IX_OzonetelUploads_TransactionId
        ON dbo.OzonetelUploads (TransactionId);
GO

-- Upload history is always read newest-first for one campaign.
IF NOT EXISTS (SELECT 1 FROM sys.indexes
    WHERE name = 'IX_OzonetelUploads_Campaign_Created'
      AND object_id = OBJECT_ID('dbo.OzonetelUploads'))
    CREATE INDEX IX_OzonetelUploads_Campaign_Created
        ON dbo.OzonetelUploads (CampaignId, CreatedDate DESC);
GO
