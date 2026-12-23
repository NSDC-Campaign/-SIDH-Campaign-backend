namespace SIDH_Api.Helpers
{
    /// <summary>The states of one uploaded SMS file (CampaignSmsFile).</summary>
    public static class SmsFileStatus
    {
        /// <summary>Being built. Pause and Stop still work.</summary>
        public const string Preparing = "Preparing";

        /// <summary>Tata Tele accepted the file. It cannot be stopped from here any more.</summary>
        public const string Submitted = "Submitted";

        /// <summary>
        /// Uploaded, but no clear answer came back, so it may or may not have been sent. Never sent again by itself: an
        /// operator checks the Tata Tele portal and chooses "Sent" or "Send again".
        /// </summary>
        public const string Unconfirmed = "Unconfirmed";

        /// <summary>Not sent: refused, or an operator found that Tata Tele never received it. Its people are still to be sent.</summary>
        public const string Failed = "Failed";
    }
}
