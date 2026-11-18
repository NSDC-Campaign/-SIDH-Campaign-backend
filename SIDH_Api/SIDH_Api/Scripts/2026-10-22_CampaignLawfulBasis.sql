/*
    2026-10-22  Lawful basis, message class and purpose on every campaign
    ------------------------------------------------------------------
    DPDP controls INV-04, PUR-01, PUR-06, CON-07, MARK-01: each campaign should say why it may contact people,
    what kind of message it is, and what it is for.

      LawfulBasis   Consent | LegitimateUse | LegalObligation | NotStated
                      NotStated is what every EXISTING campaign gets: nothing is invented about the past, and the Client
                      confirms the real basis for each campaign (an optional setting then refuses to run a campaign that
                      still says NotStated).
      MessageClass  Service | Marketing
                      Service = the programme's own messages (a survey or registration for training the person took).
                      Marketing = promotion. A Marketing campaign is only allowed with Consent as its basis.
                      Existing campaigns are Service.
      Purpose       one plain sentence on what the campaign is for (optional; up to 300 characters)

    Nothing is changed for any existing campaign: they keep working as before.

    >>> RUN THIS BEFORE DEPLOYING THE BUILD THAT CONTAINS IT. <<<
    The build's Campaign entity includes these columns, so every campaign query fails with "Invalid column name"
    on a database that does not have them. The script is additive and harmless to the previous build.

    Idempotent: each column is added only if missing.
*/
SET NOCOUNT ON;

IF COL_LENGTH('dbo.Campaigns', 'LawfulBasis') IS NULL
    ALTER TABLE dbo.Campaigns ADD LawfulBasis NVARCHAR(30) NOT NULL CONSTRAINT DF_Campaigns_LawfulBasis DEFAULT (N'NotStated');

IF COL_LENGTH('dbo.Campaigns', 'MessageClass') IS NULL
    ALTER TABLE dbo.Campaigns ADD MessageClass NVARCHAR(20) NOT NULL CONSTRAINT DF_Campaigns_MessageClass DEFAULT (N'Service');

IF COL_LENGTH('dbo.Campaigns', 'Purpose') IS NULL
    ALTER TABLE dbo.Campaigns ADD Purpose NVARCHAR(300) NULL;

SELECT c.name AS ColumnName, t.name AS DataType, c.max_length AS MaxLength, c.is_nullable AS IsNullable
FROM   sys.columns c
JOIN   sys.types   t ON t.user_type_id = c.user_type_id
WHERE  c.object_id = OBJECT_ID('dbo.Campaigns') AND c.name IN ('LawfulBasis', 'MessageClass', 'Purpose')
ORDER  BY c.column_id;
