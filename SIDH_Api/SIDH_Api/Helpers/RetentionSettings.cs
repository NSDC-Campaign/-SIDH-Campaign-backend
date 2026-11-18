namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Retention periods. Everything is OFF by default: nothing is deleted until the Client has approved the
    /// periods (SIDH-PRIV-02) and they are set here. A period of 0 means "never purge this data set".
    ///
    ///   Retention__Enabled = true                  master switch for the purge (manual and scheduled)
    ///   Retention__Months__FormResponses = 24      form answers, counted from the submission date
    ///   Retention__Months__CampaignRecipients = 24 recipient rows, from the date sent (or submitted)
    ///   Retention__Months__MessageLogs = 12        SMS, WhatsApp and call logs, from the event date
    ///   Retention__Months__ApiLogs = 12            API transaction log
    ///   Retention__Months__AuditLogs = 24          audit trail
    ///   Retention__Months__ConsentRecords = 24     consent events (keep at least as long as the answers they cover)
    ///   Retention__SessionDaysAfterExpiry = 30     expired sign-in sessions
    ///   Retention__MaxRowsPerRun = 5000            per data set per run, so one run is never enormous
    ///   Retention__Schedule__Enabled = true        daily automatic run at Retention__Schedule__HourUtc
    /// </summary>
    public sealed class RetentionSettings
    {
        public bool Enabled { get; set; }

        public int MaxRowsPerRun { get; set; } = 5000;

        public int SessionDaysAfterExpiry { get; set; } = 30;

        public RetentionMonths Months { get; set; } = new();

        public RetentionSchedule Schedule { get; set; } = new();
    }

    public sealed class RetentionMonths
    {
        public int FormResponses { get; set; }

        public int CampaignRecipients { get; set; }

        public int MessageLogs { get; set; }

        public int ApiLogs { get; set; }

        public int AuditLogs { get; set; }

        /// <summary>Consent events, from the date recorded. Normally the same as FormResponses.</summary>
        public int ConsentRecords { get; set; }
    }

    public sealed class RetentionSchedule
    {
        public bool Enabled { get; set; }

        /// <summary>Hour of the day (0-23, UTC) the daily run starts.</summary>
        public int HourUtc { get; set; } = 21;
    }
}
