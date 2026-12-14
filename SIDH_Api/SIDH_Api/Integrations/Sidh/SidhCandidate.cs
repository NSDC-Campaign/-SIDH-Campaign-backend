namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>
    /// Candidate details resolved at the moment of sending, held in memory only.
    /// This object is never written to the database. The NSDC sync (Sidh:Source = "Nsdc") is
    /// the one place candidate data is stored: dbo.NsdcCandidates, with the name and
    /// phone number encrypted (CandidateDataProtector), decrypted only into this object.
    ///
    /// The fields below the contact block are the candidate data set the Client
    /// undertakes to supply (agreement clause 7.2). Every one is optional: SIDH may
    /// not carry them yet, and the platform must degrade rather than fail when it
    /// does not. Whether any of them are snapshotted onto a response for reporting
    /// is a separate, still-open decision — nothing here is persisted today.
    /// </summary>
    public sealed class SidhCandidate
    {
        public required string ReferenceId { get; init; }

        public string? MobileNumber { get; init; }

        public string? FullName { get; init; }

        public string? Gender { get; init; }

        public string? State { get; init; }

        /// <summary>The state's unique id (States.StateId), as reported by SIDH.</summary>
        public int? StateId { get; init; }

        public string? Email { get; init; }

        /// <summary>District / sub-national unit name — presentation only; group on <see cref="DistrictId"/>.</summary>
        public string? District { get; init; }

        /// <summary>The district's unique id, as reported by SIDH. The key for any district-level grouping.</summary>
        public int? DistrictId { get; init; }

        /// <summary>Course / job role / trade the candidate was trained in — presentation only.</summary>
        public string? Course { get; init; }

        /// <summary>The course's unique id, as reported by SIDH. The key for any course-level grouping.</summary>
        public int? CourseId { get; init; }

        /// <summary>
        /// Certification / training completion date. Drives touchpoint scheduling and
        /// post-training tracking. Null when SIDH holds no date, or holds one this
        /// application could not parse — see the mapper.
        /// </summary>
        public DateOnly? CertificationDate { get; init; }

        /// <summary>Training Partner name — presentation only; roll up on <see cref="TrainingPartnerId"/>.</summary>
        public string? TrainingPartner { get; init; }

        /// <summary>The Training Partner's unique id. A partner runs many centres, so this is the roll-up key.</summary>
        public int? TrainingPartnerId { get; init; }

        /// <summary>Training centre name — presentation only; group on <see cref="TrainingCentreId"/>.</summary>
        public string? TrainingCentre { get; init; }

        /// <summary>The training centre's unique id. Sits beneath <see cref="TrainingPartnerId"/> in the hierarchy.</summary>
        public int? TrainingCentreId { get; init; }

        /// <summary>
        /// The candidate's preferred language as a code ("hi", "pa", "mr", "en") —
        /// the same vocabulary as CampaignRecipient.Language, so it can drive IVR,
        /// WhatsApp and tele-caller routing directly. Null when SIDH holds none.
        /// </summary>
        public string? LanguagePreference { get; init; }

        /// <summary>
        /// The candidate's unique registration / certification number, used by the
        /// Client for audit trail and de-duplication. Whether this is the same value
        /// as <see cref="ReferenceId"/> is unconfirmed, so it is carried separately.
        /// </summary>
        public string? RegistrationNumber { get; init; }

        /// <summary>Current status carried forward from a prior cycle, if any (e.g. Certified, Placed, Dropped Out).</summary>
        public string? Status { get; init; }
    }
}
