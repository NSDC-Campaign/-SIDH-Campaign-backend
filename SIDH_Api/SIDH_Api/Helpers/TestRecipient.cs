namespace SIDH_Api.Helpers
{
    /// <summary>
    /// The recipient behind a campaign's test SMS: a stand-in reference ID, one per campaign and language, so the test
    /// link opens the real form in that language. It is not a candidate. A filter on CampaignRecipients (SidhContext) keeps it out of every list, count
    /// and audience, and answers sent through its link are not saved.
    /// </summary>
    public static class TestRecipient
    {
        public const string Prefix = "TEST-SMS";

        public static string For(string language) => $"{Prefix}-{language.Trim().ToLowerInvariant()}";

        public static bool Is(string? referenceId) => referenceId?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;
    }
}
