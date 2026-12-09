/*
    2026-12-09_StateLanguages.sql
    ------------------------------------------------------------------
    Sets each state's language, from the state-to-language list the client agreed (2026-12-09). A candidate with
    no usable preferred language gets the SMS, and the form, in their state's language; English when the SMS
    template has no version in that language.

      Hindi (hi)      Uttar Pradesh, Bihar, Madhya Pradesh, Rajasthan, Haryana, Himachal Pradesh, Uttarakhand,
                      Jharkhand, Chhattisgarh, Delhi, Chandigarh
      English (en)    Nagaland, Meghalaya, Mizoram, Goa, Arunachal Pradesh, Sikkim, Manipur
      Bengali (bn)    West Bengal, Tripura, Andaman and Nicobar Islands
      Marathi (mr)    Maharashtra, Dadra and Nagar Haveli and Daman and Diu
      Gujarati (gu)   Gujarat
      Punjabi (pa)    Punjab
      Odia (or)       Odisha
      Assamese (as)   Assam
      Telugu (te)     Andhra Pradesh, Telangana
      Tamil (ta)      Tamil Nadu, Puducherry
      Kannada (kn)    Karnataka
      Malayalam (ml)  Kerala, Lakshadweep
      Urdu (ur)       Jammu and Kashmir, Ladakh

    Names are matched with "&" read as "and", and with old spellings (Orissa, Pondicherry, Uttaranchal, the two
    former Dadra and Daman territories). Changes only dbo.States.LanguageCode. Safe to run more than once.
    Run 2026-12-09_CampaignLanguages.sql first (it adds Odia and Assamese).
*/
SET NOCOUNT ON;

DECLARE @Map TABLE (StateName NVARCHAR(200) NOT NULL, LanguageCode NVARCHAR(10) NOT NULL);
INSERT INTO @Map (StateName, LanguageCode) VALUES
    (N'Uttar Pradesh', 'hi'), (N'Bihar', 'hi'), (N'Madhya Pradesh', 'hi'), (N'Rajasthan', 'hi'), (N'Haryana', 'hi'),
    (N'Himachal Pradesh', 'hi'), (N'Uttarakhand', 'hi'), (N'Uttaranchal', 'hi'), (N'Jharkhand', 'hi'),
    (N'Chhattisgarh', 'hi'), (N'Chattisgarh', 'hi'), (N'Delhi', 'hi'), (N'NCT of Delhi', 'hi'), (N'New Delhi', 'hi'),
    (N'Chandigarh', 'hi'),
    (N'Nagaland', 'en'), (N'Meghalaya', 'en'), (N'Mizoram', 'en'), (N'Goa', 'en'), (N'Arunachal Pradesh', 'en'),
    (N'Sikkim', 'en'), (N'Manipur', 'en'),
    (N'West Bengal', 'bn'), (N'Tripura', 'bn'), (N'Andaman and Nicobar Islands', 'bn'), (N'Andaman and Nicobar', 'bn'),
    (N'Maharashtra', 'mr'), (N'Dadra and Nagar Haveli and Daman and Diu', 'mr'), (N'Dadra and Nagar Haveli', 'mr'),
    (N'Daman and Diu', 'mr'),
    (N'Gujarat', 'gu'),
    (N'Punjab', 'pa'),
    (N'Odisha', 'or'), (N'Orissa', 'or'),
    (N'Assam', 'as'),
    (N'Andhra Pradesh', 'te'), (N'Telangana', 'te'),
    (N'Tamil Nadu', 'ta'), (N'Puducherry', 'ta'), (N'Pondicherry', 'ta'),
    (N'Karnataka', 'kn'),
    (N'Kerala', 'ml'), (N'Lakshadweep', 'ml'),
    (N'Jammu and Kashmir', 'ur'), (N'Ladakh', 'ur');

UPDATE s
SET s.LanguageCode = m.LanguageCode
FROM dbo.States s
JOIN @Map m
  ON LOWER(LTRIM(RTRIM(REPLACE(s.StateName, N'&', N'and')))) = LOWER(m.StateName)
WHERE ISNULL(s.LanguageCode, '') <> m.LanguageCode;

PRINT CONCAT(@@ROWCOUNT, ' state(s) updated.');

/*
    CHECK (read only): every state and its language. Any active state still on NULL, or on 'en' when it should not
    be, has a name this script did not recognise: set it by hand, e.g.
      UPDATE dbo.States SET LanguageCode = 'hi' WHERE StateId = <id>;

    SELECT StateId, StateName, LanguageCode, IsActive FROM dbo.States ORDER BY LanguageCode, StateName;
*/
