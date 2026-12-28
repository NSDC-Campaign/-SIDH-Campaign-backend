using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>One uploaded file of an SMS send. Each file is one campaign on the Tata Tele portal.</summary>
    public class CampaignSmsFileResponse
    {
        public int FileId { get; set; }

        public int FileNumber { get; set; }

        /// <summary>"Hindi": the language of this file.</summary>
        public string Language { get; set; } = string.Empty;

        /// <summary>Preparing, Uploading, Submitted, Unconfirmed or Failed.</summary>
        public string Status { get; set; } = string.Empty;

        public int PeopleCount { get; set; }

        /// <summary>Tata Tele's ID for this file, to find it on their portal.</summary>
        public string? ProviderCampaignId { get; set; }

        public string? ErrorMessage { get; set; }

        public DateTime? UploadStartedDate { get; set; }

        public DateTime? SubmittedDate { get; set; }
    }

    /// <summary>What an SMS campaign is about to send (GET api/campaigns/{id}/sms-check). Nothing is sent by asking.</summary>
    public class CampaignSmsCheckResponse
    {
        /// <summary>Why it cannot be sent yet, in plain words; null when it can.</summary>
        public string? Problem { get; set; }

        /// <summary>True when the send goes out as files, so it cannot be stopped once a file is uploaded.</summary>
        public bool ByFile { get; set; }

        /// <summary>The message in each of the campaign's languages.</summary>
        public List<CampaignSmsMessageResponse> Messages { get; set; } = new();

        public int PeoplePerFile { get; set; }
    }

    public class CampaignSmsMessageResponse
    {
        /// <summary>"en", "hi".</summary>
        public string Language { get; set; } = string.Empty;

        public string LanguageName { get; set; } = string.Empty;

        public string TemplateName { get; set; } = string.Empty;

        /// <summary>The message as a person will see it, with an example link and [State]-style marks for other values.</summary>
        public string Message { get; set; } = string.Empty;
    }

    /// <summary>The files a send is made of, in the order they go out (POST api/campaigns/{id}/sms-count). Sends nothing.</summary>
    public class CampaignSmsCountResponse
    {
        public int People { get; set; }

        /// <summary>About how many files, and so campaigns on the Tata Tele portal.</summary>
        public int Files { get; set; }

        /// <summary>People whose language is none of the campaign's. They get no SMS.</summary>
        public int WithoutLanguage { get; set; }

        /// <summary>People without a valid mobile number. They get no SMS.</summary>
        public int WithoutNumber { get; set; }

        /// <summary>States with fewer people than this share a file with others of the same language.</summary>
        public int SmallStatePeople { get; set; }

        /// <summary>In sending order: small states together by language, then the big states from smallest to biggest.</summary>
        public List<CampaignSmsPlanRow> Plan { get; set; } = new();
    }

    /// <summary>One row of the plan: a big state, or the small states of one language together.</summary>
    public class CampaignSmsPlanRow
    {
        /// <summary>"Hindi".</summary>
        public string LanguageName { get; set; } = string.Empty;

        /// <summary>Smallest first.</summary>
        public List<CampaignSmsPlanState> States { get; set; } = new();

        public int People { get; set; }

        public int Files { get; set; }
    }

    public class CampaignSmsPlanState
    {
        public string State { get; set; } = string.Empty;

        public int People { get; set; }
    }

    public class SendTestSmsRequest
    {
        /// <summary>Which of the campaign's languages to test. May be left out when it has only one.</summary>
        [StringLength(10)]
        public string? Language { get; set; }

        /// <summary>The operator's own mobile number. Used once and not saved.</summary>
        [Required(ErrorMessage = "Enter a mobile number for the test.")]
        [StringLength(20)]
        public string? MobileNumber { get; set; }
    }

    public class ResolveSmsFileRequest
    {
        /// <summary>True: Tata Tele's portal shows the file, so it was sent. False: it does not, so send it again.</summary>
        [Required]
        public bool? WasSent { get; set; }
    }
}
