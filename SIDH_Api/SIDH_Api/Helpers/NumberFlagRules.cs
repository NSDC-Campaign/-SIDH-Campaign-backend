namespace SIDH_Api.Helpers
{
    /// <summary>Why a candidate's number is flagged.</summary>
    public static class NumberFlagReason
    {
        /// <summary>The number works but reaches someone else.</summary>
        public const string WrongNumber = "WrongNumber";

        /// <summary>The number does not exist or cannot be dialled.</summary>
        public const string InvalidNumber = "InvalidNumber";

        public static readonly string[] Values = { WrongNumber, InvalidNumber };

        /// <summary>A plain label for screens and the Excel file.</summary>
        public static string Label(string? reason) => reason switch
        {
            WrongNumber => "Wrong number",
            InvalidNumber => "Invalid number",
            _ => reason ?? string.Empty,
        };
    }

    public static class NumberFlagMessages
    {
        /// <summary>Why a single send, retry or call was refused.</summary>
        public const string Blocked =
            "This candidate's number is flagged as wrong, so nothing was sent (it would reach someone else). Clear the flag under Numbers to fix once SIDH has the right number.";
    }

    /// <summary>What raised a flag.</summary>
    public static class NumberFlagSource
    {
        /// <summary>The disposition an agent chose at the end of a dialer call.</summary>
        public const string DialerDisposition = "DialerDisposition";
    }

    /// <summary>What a disposition says about the candidate's number.</summary>
    public enum DispositionMeaning
    {
        /// <summary>Says nothing about the number (e.g. "Not Reachable", which can be a phone switched off).</summary>
        None,

        /// <summary>The number reached someone else.</summary>
        WrongNumber,

        /// <summary>The number does not exist.</summary>
        InvalidNumber,

        /// <summary>The agent spoke to the candidate, so the number is right.</summary>
        NumberWorks,
    }

    /// <summary>
    /// Sorts an agent's disposition into what it means for the number. The lists are settings, so a disposition added
    /// in the dialer's portal is handled by changing configuration, not code. Matching ignores case and surrounding
    /// spaces, and a disposition may be given by its name or its code.
    /// </summary>
    public static class DispositionRules
    {
        public static DispositionMeaning Classify(
            string? disposition,
            IEnumerable<string>? wrongNumber,
            IEnumerable<string>? invalidNumber,
            IEnumerable<string>? numberWorks)
        {
            string value = (disposition ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return DispositionMeaning.None;
            }

            // Checked in this order so a value listed twice by mistake errs on the side of not contacting a stranger.
            if (Matches(value, wrongNumber))
            {
                return DispositionMeaning.WrongNumber;
            }

            if (Matches(value, invalidNumber))
            {
                return DispositionMeaning.InvalidNumber;
            }

            return Matches(value, numberWorks) ? DispositionMeaning.NumberWorks : DispositionMeaning.None;
        }

        public static string? ReasonFor(DispositionMeaning meaning) => meaning switch
        {
            DispositionMeaning.WrongNumber => NumberFlagReason.WrongNumber,
            DispositionMeaning.InvalidNumber => NumberFlagReason.InvalidNumber,
            _ => null,
        };

        private static bool Matches(string value, IEnumerable<string>? list) =>
            list is not null && list.Any(v => string.Equals(v?.Trim(), value, StringComparison.OrdinalIgnoreCase));
    }
}
