/*
    Check_MfaAndRoleReadiness.sql   (READ-ONLY: it changes nothing)
    ------------------------------------------------------------------
    Run on the database you are about to configure (production, when you are ready). It answers three
    questions before you switch anything on:

      1. Who is an administrator and has not yet enrolled in two-step verification?
         (Mfa__Enforce is safe once section 1 is empty. If it is not empty those people are not locked
         out: they are walked through enrolment at their next sign-in, so they need their phone with an
         authenticator app at hand when they do.)
      2. Which roles exist, how many people hold each, and who has no role or is inactive?
      3. If the proposed role mapping were switched on, who would lose access to what?
         (Edit the VALUES list in section 3 to the mapping the client approves.)

    Output contains user names and roles only: no passwords, no secrets, no candidate data.
    Safe to run repeatedly.
*/
SET NOCOUNT ON;

PRINT '=== 1. Administrators and their two-step verification status';
-- The roles that must use it: keep in step with Mfa__RequiredRoles (default: Super Admin, Admin).
SELECT u.UserName,
       u.FullName,
       CASE WHEN u.IsActive = 1 THEN 'active' ELSE 'INACTIVE' END                   AS AccountState,
       STRING_AGG(r.RoleName, ', ')                                                  AS Roles,
       CASE WHEN u.MfaEnabled = 1 THEN 'ENROLLED' ELSE 'NOT ENROLLED' END            AS TwoStep,
       u.MfaEnrolledAt,
       (SELECT MAX(a.CreatedDate) FROM AuditLogs a WHERE a.UserId = u.UserId AND a.Action = 'Login') AS LastSignIn
FROM Users u
JOIN UserRoles ur ON ur.UserId = u.UserId
JOIN Roles r      ON r.RoleId  = ur.RoleId
WHERE u.UserId IN (SELECT ur2.UserId FROM UserRoles ur2 JOIN Roles r2 ON r2.RoleId = ur2.RoleId
                   WHERE r2.RoleName IN (N'Super Admin', N'Admin'))
GROUP BY u.UserId, u.UserName, u.FullName, u.IsActive, u.MfaEnabled, u.MfaEnrolledAt
ORDER BY u.MfaEnabled, u.UserName;

PRINT '=== 1b. ACTIVE administrators who have NOT enrolled (this list should be empty before you enforce)';
SELECT u.UserName, u.FullName, STRING_AGG(r.RoleName, ', ') AS Roles
FROM Users u
JOIN UserRoles ur ON ur.UserId = u.UserId
JOIN Roles r      ON r.RoleId  = ur.RoleId
WHERE u.IsActive = 1 AND u.MfaEnabled = 0
  AND u.UserId IN (SELECT ur2.UserId FROM UserRoles ur2 JOIN Roles r2 ON r2.RoleId = ur2.RoleId
                   WHERE r2.RoleName IN (N'Super Admin', N'Admin'))
GROUP BY u.UserId, u.UserName, u.FullName;

PRINT '=== 2. Roles and how many ACTIVE users hold each';
SELECT r.RoleName, COUNT(CASE WHEN u.IsActive = 1 THEN 1 END) AS ActiveUsers, COUNT(u.UserId) AS AllUsers
FROM Roles r
LEFT JOIN UserRoles ur ON ur.RoleId = r.RoleId
LEFT JOIN Users u      ON u.UserId  = ur.UserId
GROUP BY r.RoleName
ORDER BY r.RoleName;

PRINT '=== 2b. Active users who hold NO role (every policy that has a list would refuse them)';
SELECT u.UserName, u.FullName
FROM Users u
WHERE u.IsActive = 1 AND NOT EXISTS (SELECT 1 FROM UserRoles ur WHERE ur.UserId = u.UserId);

PRINT '=== 3. Who would lose access under the proposed mapping (edit the list to the approved one)';
DECLARE @Mapping TABLE (Policy NVARCHAR(40), RoleName NVARCHAR(50));
INSERT INTO @Mapping (Policy, RoleName) VALUES
    (N'CandidateDirectory', N'Admin'), (N'CandidateDirectory', N'Campaign Manager'), (N'CandidateDirectory', N'Supervisor'),
    (N'CampaignOperations', N'Admin'), (N'CampaignOperations', N'Campaign Manager'),
    (N'Messaging',          N'Admin'), (N'Messaging',          N'Campaign Manager'),
    (N'ContentManagement',  N'Admin'), (N'ContentManagement',  N'Campaign Manager'),
    (N'Reporting',          N'Admin'), (N'Reporting',          N'Campaign Manager'), (N'Reporting', N'Supervisor'), (N'Reporting', N'Auditor');
-- 'Super Admin' always passes every policy and is never listed.

DECLARE @Policies TABLE (Policy NVARCHAR(40));
INSERT INTO @Policies VALUES (N'CandidateDirectory'), (N'CampaignOperations'), (N'Messaging'), (N'ContentManagement'), (N'Reporting');

SELECT u.UserName,
       ISNULL((SELECT STRING_AGG(r.RoleName, ', ') FROM UserRoles ur JOIN Roles r ON r.RoleId = ur.RoleId WHERE ur.UserId = u.UserId), '(no role)') AS Roles,
       ISNULL((SELECT STRING_AGG(p.Policy, ', ') FROM @Policies p
               WHERE NOT EXISTS (SELECT 1 FROM UserRoles ur JOIN Roles r ON r.RoleId = ur.RoleId
                                 WHERE ur.UserId = u.UserId
                                   AND (r.RoleName = N'Super Admin'
                                        OR EXISTS (SELECT 1 FROM @Mapping m WHERE m.Policy = p.Policy AND m.RoleName = r.RoleName)))), 'none') AS WouldBeRefusedFor
FROM Users u
WHERE u.IsActive = 1
ORDER BY u.UserName;
