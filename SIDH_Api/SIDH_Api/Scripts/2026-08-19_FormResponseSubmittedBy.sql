/*
    2026-08-19  Form-response source identification (Ozonetel agent workflow)
    ------------------------------------------------------------------
    Adds submission-source columns to FormResponses so a response can be
    attributed to the candidate (self-service link) or an Ozonetel agent
    (agent screen-pop link):

      SubmittedBy  'Candidate' | 'OzonetelAgent'  (existing rows backfilled
                   to 'Candidate' — every pre-existing submission was
                   self-service by definition)
      AgentId      Ozonetel agent identifier (agent submissions only)
      CallId       Ozonetel call id / UCID (agent submissions only)

    No PII is introduced — agent/call ids identify Ozonetel operators and
    calls, not candidates.

    Idempotent: safe to run repeatedly.
*/

IF COL_LENGTH('dbo.FormResponses', 'SubmittedBy') IS NULL
BEGIN
    ALTER TABLE dbo.FormResponses ADD SubmittedBy NVARCHAR(20) NULL;
END
GO

IF COL_LENGTH('dbo.FormResponses', 'AgentId') IS NULL
BEGIN
    ALTER TABLE dbo.FormResponses ADD AgentId NVARCHAR(100) NULL;
END
GO

IF COL_LENGTH('dbo.FormResponses', 'CallId') IS NULL
BEGIN
    ALTER TABLE dbo.FormResponses ADD CallId NVARCHAR(100) NULL;
END
GO

-- Every submission recorded before this feature existed was made by the
-- candidate through their own link.
UPDATE dbo.FormResponses SET SubmittedBy = 'Candidate' WHERE SubmittedBy IS NULL;
GO
