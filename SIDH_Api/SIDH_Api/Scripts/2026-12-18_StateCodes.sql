/*
    2026-12-18_StateCodes.sql
    ------------------------------------------------------------------
    Sets each state's code to NSDC's state code, from the state list the client shared (State_report.csv,
    2026-12-18). These are the same numbers the NSDC API sends as canStateId (UTTARAKHAND = 5). They replace the
    two-letter codes (AP, UK...) in dbo.States.StateCode.

    Also renames "Dadra and Nagar Haveli and Daman and Diu" to "The Dadra and Nagar Haveli and Daman and Diu",
    as NSDC spells it, so a sync of that state alone asks NSDC for the name it knows.

    Changes only dbo.States.StateCode and that one StateName. State ids do not change, so campaigns, form
    answers and languages keep their states.

    States are matched by name, ignoring case, spaces, dots and hyphens, "&" for "and", a leading "The", and old
    spellings (Orissa, Pondicherry, Uttaranchal, NCT of Delhi...).

    The script stops without changing anything when two rows of dbo.States are the same state (each code may be
    used once). Safe to run more than once.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Nsdc TABLE (StateName NVARCHAR(200) NOT NULL, StateCode NVARCHAR(10) NOT NULL);
INSERT INTO @Nsdc (StateName, StateCode) VALUES
    (N'HARYANA', N'6'), (N'JAMMU AND KASHMIR', N'1'), (N'JHARKHAND', N'20'), (N'KERALA', N'32'),
    (N'LAKSHADWEEP', N'31'), (N'MADHYA PRADESH', N'23'), (N'ANDAMAN AND NICOBAR ISLANDS', N'35'),
    (N'ANDHRA PRADESH', N'28'), (N'ARUNACHAL PRADESH', N'12'), (N'MANIPUR', N'14'), (N'MEGHALAYA', N'17'),
    (N'MIZORAM', N'15'), (N'NAGALAND', N'13'), (N'ODISHA', N'21'), (N'TAMIL NADU', N'33'), (N'UTTAR PRADESH', N'9'),
    (N'PUNJAB', N'3'), (N'WEST BENGAL', N'19'), (N'LADAKH', N'37'), (N'ASSAM', N'18'), (N'BIHAR', N'10'),
    (N'CHANDIGARH', N'4'), (N'CHHATTISGARH', N'22'), (N'DELHI', N'7'), (N'GOA', N'30'), (N'GUJARAT', N'24'),
    (N'HIMACHAL PRADESH', N'2'), (N'KARNATAKA', N'29'), (N'MAHARASHTRA', N'27'), (N'SIKKIM', N'11'),
    (N'TRIPURA', N'16'), (N'UTTARAKHAND', N'5'), (N'PUDUCHERRY', N'34'), (N'RAJASTHAN', N'8'), (N'TELANGANA', N'36'),
    (N'THE DADRA AND NAGAR HAVELI AND DAMAN AND DIU', N'38');

-- Old or other spellings, as cleaned keys, to the cleaned key of NSDC's name.
DECLARE @Alias TABLE (AliasKey NVARCHAR(200) NOT NULL, NsdcKey NVARCHAR(200) NOT NULL);
INSERT INTO @Alias (AliasKey, NsdcKey) VALUES
    (N'orissa', N'odisha'), (N'pondicherry', N'puducherry'), (N'uttaranchal', N'uttarakhand'),
    (N'chattisgarh', N'chhattisgarh'), (N'nctofdelhi', N'delhi'), (N'newdelhi', N'delhi'),
    (N'jandk', N'jammuandkashmir'), (N'andamanandnicobar', N'andamanandnicobarislands'),
    (N'dadraandnagarhaveli', N'dadraandnagarhavelianddamananddiu'), (N'damananddiu', N'dadraandnagarhavelianddamananddiu');

-- Cleaned key: lower case, "&" as "and", no spaces, dots or hyphens, no leading "the".
DECLARE @Rows TABLE (StateId INT NOT NULL, StateName NVARCHAR(200) NOT NULL, OldCode NVARCHAR(10) NULL, NameKey NVARCHAR(200) NOT NULL);
INSERT INTO @Rows (StateId, StateName, OldCode, NameKey)
SELECT s.StateID, s.StateName, s.StateCode,
       REPLACE(REPLACE(REPLACE(REPLACE(LOWER(LTRIM(RTRIM(s.StateName))), N'&', N'and'), N' ', N''), N'.', N''), N'-', N'')
FROM dbo.States s;
UPDATE @Rows SET NameKey = SUBSTRING(NameKey, 4, 200) WHERE NameKey LIKE N'the%' AND NameKey <> N'the';
UPDATE r SET NameKey = a.NsdcKey FROM @Rows r JOIN @Alias a ON a.AliasKey = r.NameKey;

DECLARE @Match TABLE (StateId INT NOT NULL, StateName NVARCHAR(200) NOT NULL, OldCode NVARCHAR(10) NULL,
                      NewCode NVARCHAR(10) NOT NULL, NsdcName NVARCHAR(200) NOT NULL);
INSERT INTO @Match (StateId, StateName, OldCode, NewCode, NsdcName)
SELECT r.StateId, r.StateName, r.OldCode, n.StateCode, n.StateName
FROM @Rows r
JOIN @Nsdc n
  ON REPLACE(REPLACE(LOWER(n.StateName), N' ', N''), N'thedadra', N'dadra') = r.NameKey;

-- Refuse when two rows are the same state, or a row left out already holds one of the new codes.
IF EXISTS (SELECT 1 FROM @Match GROUP BY NewCode HAVING COUNT(*) > 1)
   OR EXISTS (SELECT 1 FROM @Rows r WHERE r.StateId NOT IN (SELECT StateId FROM @Match)
                                     AND r.OldCode IN (SELECT StateCode FROM @Nsdc))
BEGIN
    SELECT m.NewCode, m.NsdcName, m.StateId, m.StateName
    FROM @Match m
    WHERE m.NewCode IN (SELECT NewCode FROM @Match GROUP BY NewCode HAVING COUNT(*) > 1)
    ORDER BY m.NewCode, m.StateId;
    RAISERROR(N'Nothing changed: some states appear twice in dbo.States (listed above), or a state not in the NSDC list already uses one of its codes. Merge or rename those rows first.', 16, 1);
    RETURN;
END;

BEGIN TRANSACTION;

UPDATE s
SET s.StateCode = m.NewCode
FROM dbo.States s
JOIN @Match m ON m.StateId = s.StateID
WHERE ISNULL(s.StateCode, N'') <> m.NewCode;
PRINT CONCAT(@@ROWCOUNT, ' state code(s) updated.');

UPDATE s
SET s.StateName = N'The Dadra and Nagar Haveli and Daman and Diu'
FROM dbo.States s
JOIN @Match m ON m.StateId = s.StateID
WHERE m.NewCode = N'38' AND s.StateName <> N'The Dadra and Nagar Haveli and Daman and Diu';
PRINT CONCAT(@@ROWCOUNT, ' state name(s) updated.');

COMMIT TRANSACTION;

-- States in the NSDC list with no row in dbo.States (none expected): add them by hand if any are listed.
SELECT n.StateCode AS MissingCode, n.StateName AS MissingState
FROM @Nsdc n
WHERE n.StateCode NOT IN (SELECT NewCode FROM @Match);

/*
    CHECK (read only): every state with its code. A state with a two-letter code was not in the NSDC list.

    SELECT StateID, StateName, StateCode, LanguageCode, IsActive FROM dbo.States ORDER BY TRY_CAST(StateCode AS INT), StateName;
*/
