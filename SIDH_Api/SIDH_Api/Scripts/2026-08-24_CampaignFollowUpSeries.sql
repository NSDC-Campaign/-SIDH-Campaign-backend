/*
    2026-08-24  Campaign follow-up series
    ------------------------------------------------------------------
    Lets a campaign be created as a follow-up of an earlier one, so a
    later channel can chase the candidates who still have not submitted
    the form:

      SourceCampaignId     the campaign the operator chose to follow up
                           (provenance; NULL = a standalone campaign)
      RootCampaignId       head of the follow-up series. A standalone
                           campaign is its own root; a follow-up inherits
                           its source's root. Every campaign sharing a root
                           forms one series.
      AudienceMode         'All' | 'NonResponders' | 'Responders'
                           (NULL = All, i.e. the pre-existing behaviour)
      IncludeNewCandidates whether candidates that joined SIDH after the
                           series began are swept into this campaign

    Why a root rather than a chain: "contacted" and "responded" are
    accumulated across the WHOLE series, not as a delta against the one
    campaign named in SourceCampaignId. A candidate who answers their
    original SMS link a week after the WhatsApp campaign went out has
    responded, even though it is the first campaign's recipient row that
    flipped — and a candidate who was in the first campaign but never
    actually pushed in the second stays in the pool instead of being lost.
    Following up the first or the latest campaign of a series therefore
    resolves to the same audience.

    Existing campaigns are backfilled as their own single-campaign series,
    with no audience rule, so their behaviour is unchanged.

    No PII is introduced.

    Idempotent: safe to run repeatedly.
*/

IF COL_LENGTH('dbo.Campaigns', 'SourceCampaignId') IS NULL
BEGIN
    ALTER TABLE dbo.Campaigns ADD SourceCampaignId INT NULL;
END
GO

IF COL_LENGTH('dbo.Campaigns', 'RootCampaignId') IS NULL
BEGIN
    ALTER TABLE dbo.Campaigns ADD RootCampaignId INT NULL;
END
GO

IF COL_LENGTH('dbo.Campaigns', 'AudienceMode') IS NULL
BEGIN
    ALTER TABLE dbo.Campaigns ADD AudienceMode NVARCHAR(20) NULL;
END
GO

IF COL_LENGTH('dbo.Campaigns', 'IncludeNewCandidates') IS NULL
BEGIN
    ALTER TABLE dbo.Campaigns ADD IncludeNewCandidates BIT NOT NULL
        CONSTRAINT DF_Campaigns_IncludeNewCandidates DEFAULT (0);
END
GO

-- Self-reference. NO ACTION deliberately: deleting a campaign must never
-- cascade into the follow-ups built on top of it.
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Campaigns_SourceCampaign')
BEGIN
    ALTER TABLE dbo.Campaigns WITH CHECK ADD CONSTRAINT FK_Campaigns_SourceCampaign
        FOREIGN KEY (SourceCampaignId) REFERENCES dbo.Campaigns (CampaignId);
END
GO

-- Resolving a series reads every campaign sharing a root.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Campaigns_RootCampaignId' AND object_id = OBJECT_ID('dbo.Campaigns'))
BEGIN
    CREATE INDEX IX_Campaigns_RootCampaignId ON dbo.Campaigns (RootCampaignId);
END
GO

-- Every campaign that predates follow-ups is its own series of one.
UPDATE dbo.Campaigns SET RootCampaignId = CampaignId WHERE RootCampaignId IS NULL;
GO
