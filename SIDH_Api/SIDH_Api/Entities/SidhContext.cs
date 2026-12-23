using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;

namespace SIDH_Api.Entities;

public partial class SidhContext : DbContext
{
    public SidhContext()
    {
    }

    public SidhContext(DbContextOptions<SidhContext> options)
        : base(options)
    {
    }

    public virtual DbSet<ApitransactionLog> ApitransactionLogs { get; set; }

    public virtual DbSet<AuditLog> AuditLogs { get; set; }

    public virtual DbSet<ContactSuppression> ContactSuppressions { get; set; }

    public virtual DbSet<DialerCall> DialerCalls { get; set; }

    public virtual DbSet<NumberFlag> NumberFlags { get; set; }

    public virtual DbSet<LegalHold> LegalHolds { get; set; }

    public virtual DbSet<ConsentRecord> ConsentRecords { get; set; }

    public virtual DbSet<ResponseCorrection> ResponseCorrections { get; set; }

    public virtual DbSet<DeletionLog> DeletionLogs { get; set; }

    public virtual DbSet<Campaign> Campaigns { get; set; }

    public virtual DbSet<CampaignRecipient> CampaignRecipients { get; set; }

    public virtual DbSet<CommunicationProvider> CommunicationProviders { get; set; }

    public virtual DbSet<DashboardWidget> DashboardWidgets { get; set; }

    public virtual DbSet<Form> Forms { get; set; }

    public virtual DbSet<FormField> FormFields { get; set; }

    public virtual DbSet<FormResponse> FormResponses { get; set; }

    public virtual DbSet<FormOpen> FormOpens { get; set; }

    public virtual DbSet<FormResponseDetail> FormResponseDetails { get; set; }

    public virtual DbSet<Ivrslog> Ivrslogs { get; set; }

    public virtual DbSet<Language> Languages { get; set; }

    public virtual DbSet<DialerUpload> DialerUploads { get; set; }

    public virtual DbSet<State> States { get; set; }

    public virtual DbSet<CandidateImport> CandidateImports { get; set; }

    public virtual DbSet<NsdcCandidate> NsdcCandidates { get; set; }

    public virtual DbSet<NsdcSyncRun> NsdcSyncRuns { get; set; }

    public virtual DbSet<NsdcSyncPart> NsdcSyncParts { get; set; }

    public virtual DbSet<CampaignRun> CampaignRuns { get; set; }

    public virtual DbSet<CampaignSmsFile> CampaignSmsFiles { get; set; }

    public virtual DbSet<CampaignSkip> CampaignSkips { get; set; }

    public virtual DbSet<SmsTemplateMaster> SmsTemplateMasters { get; set; }

    public virtual DbSet<SmsTemplateLanguage> SmsTemplateLanguages { get; set; }

    public virtual DbSet<CampaignState> CampaignStates { get; set; }

    public virtual DbSet<CampaignLanguage> CampaignLanguages { get; set; }

    public virtual DbSet<CampaignSmsTemplate> CampaignSmsTemplates { get; set; }

    public virtual DbSet<Permission> Permissions { get; set; }

    public virtual DbSet<Refreshtoken> Refreshtokens { get; set; }

    public virtual DbSet<Role> Roles { get; set; }

    public virtual DbSet<Setting> Settings { get; set; }

    public virtual DbSet<Smslog> Smslogs { get; set; }

    public virtual DbSet<User> Users { get; set; }

    public virtual DbSet<WhatsAppLog> WhatsAppLogs { get; set; }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseSqlServer("Name=ConnectionStrings:DefaultConnection");

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ApitransactionLog>(entity =>
        {
            entity.HasKey(e => e.ApiLogId).HasName("PK__APITrans__F842F02085D3A93C");

            entity.ToTable("APITransactionLogs");

            entity.Property(e => e.ApiName).HasMaxLength(200);
            entity.Property(e => e.CorrelationId).HasDefaultValueSql("(newid())");
            entity.Property(e => e.HttpMethod).HasMaxLength(20);
            entity.Property(e => e.IsSuccess).HasDefaultValue(true);
            entity.Property(e => e.RequestTime).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.RequestUrl).HasMaxLength(1000);
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.HasKey(e => e.AuditId).HasName("PK__AuditLog__A17F2398CC4D944E");

            entity.Property(e => e.Action).HasMaxLength(200);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.EntityId).HasMaxLength(100);
            entity.Property(e => e.EntityName).HasMaxLength(100);

            // Request context (Scripts/2026-10-16_AuditLogContext.sql).
            entity.Property(e => e.IpAddress).HasMaxLength(64);
            entity.Property(e => e.UserAgent).HasMaxLength(100);
            entity.Property(e => e.Detail).HasMaxLength(500);
        });

        // Do-not-contact list (Scripts/2026-10-19_ContactSuppressions.sql).
        modelBuilder.Entity<ContactSuppression>(entity =>
        {
            entity.HasKey(e => e.SuppressionId).HasName("PK_ContactSuppressions");

            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.Channel).HasMaxLength(20);
            entity.Property(e => e.Reason).HasMaxLength(30);
            entity.Property(e => e.Note).HasMaxLength(200);
            entity.Property(e => e.RemovedNote).HasMaxLength(200);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
        });

        // Dialer calls and wrong-number flags (Scripts/2026-11-11_DialerCallsAndNumberFlags.sql).
        modelBuilder.Entity<DialerCall>(entity =>
        {
            entity.HasKey(e => e.DialerCallId).HasName("PK_DialerCalls");

            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.CallId).HasMaxLength(200);
            entity.Property(e => e.ProviderCampaignId).HasMaxLength(100);
            entity.Property(e => e.CallStatus).HasMaxLength(50);
            entity.Property(e => e.HangupCause).HasMaxLength(100);
            entity.Property(e => e.Disposition).HasMaxLength(100);
            entity.Property(e => e.SubDisposition).HasMaxLength(100);
            entity.Property(e => e.Agent).HasMaxLength(50);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");

            entity.HasOne(d => d.Campaign).WithMany()
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_DialerCalls_Campaign");
        });

        modelBuilder.Entity<NumberFlag>(entity =>
        {
            entity.HasKey(e => e.NumberFlagId).HasName("PK_NumberFlags");

            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.Reason).HasMaxLength(30);
            entity.Property(e => e.Channel).HasMaxLength(20);
            entity.Property(e => e.Source).HasMaxLength(30);
            entity.Property(e => e.Detail).HasMaxLength(100);
            entity.Property(e => e.CallId).HasMaxLength(100);
            entity.Property(e => e.Agent).HasMaxLength(50);
            entity.Property(e => e.ClearedNote).HasMaxLength(200);
            entity.Property(e => e.FlaggedDate).HasDefaultValueSql("(sysutcdatetime())");
        });

        // Consent events (Scripts/2026-10-21_ConsentRecords.sql). The table has an append-only trigger, which EF must
        // be told about so it inserts without an OUTPUT clause that SQL Server refuses on tables with triggers.
        modelBuilder.Entity<ConsentRecord>(entity =>
        {
            entity.ToTable(tb => tb.HasTrigger("TR_ConsentRecords_AppendOnly"));
            entity.HasKey(e => e.ConsentId).HasName("PK_ConsentRecords");

            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.Event).HasMaxLength(12);
            entity.Property(e => e.Purpose).HasMaxLength(300);
            entity.Property(e => e.NoticeVersion).HasMaxLength(30);
            entity.Property(e => e.Method).HasMaxLength(30);
            entity.Property(e => e.Channel).HasMaxLength(30);
            entity.Property(e => e.PrevHash).HasMaxLength(64).IsFixedLength();
            entity.Property(e => e.RowHash).HasMaxLength(64).IsFixedLength();
            entity.Property(e => e.RecordedAt).HasDefaultValueSql("(sysutcdatetime())");
        });

        // Corrections to submitted answers (Scripts/2026-10-23_ResponseCorrections.sql). Deleted with their response.
        modelBuilder.Entity<ResponseCorrection>(entity =>
        {
            entity.HasKey(e => e.CorrectionId).HasName("PK_ResponseCorrections");

            entity.Property(e => e.FieldName).HasMaxLength(100);
            entity.Property(e => e.Reason).HasMaxLength(300);
            entity.Property(e => e.RequestReference).HasMaxLength(100);
            entity.Property(e => e.CorrectedDate).HasDefaultValueSql("(sysutcdatetime())");

            entity.HasIndex(e => new { e.ResponseId, e.CorrectionId }, "IX_ResponseCorrections_ResponseId");

            entity.HasOne<FormResponse>().WithMany()
                .HasForeignKey(d => d.ResponseId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_ResponseCorrections_FormResponses");
        });

        // Legal holds and the deletion log (Scripts/2026-10-20_RetentionAndLegalHold.sql).
        modelBuilder.Entity<LegalHold>(entity =>
        {
            entity.HasKey(e => e.HoldId).HasName("PK_LegalHolds");

            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.Reference).HasMaxLength(100);
            entity.Property(e => e.Note).HasMaxLength(200);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
        });

        modelBuilder.Entity<DeletionLog>(entity =>
        {
            entity.HasKey(e => e.DeletionId).HasName("PK_DeletionLogs");

            entity.Property(e => e.Kind).HasMaxLength(20);
            entity.Property(e => e.DataSet).HasMaxLength(40);
            entity.Property(e => e.Criteria).HasMaxLength(200);
            entity.Property(e => e.RequestRef).HasMaxLength(100);
            entity.Property(e => e.SubjectHash).HasMaxLength(32);
            entity.Property(e => e.RunDate).HasDefaultValueSql("(sysutcdatetime())");
        });

        modelBuilder.Entity<Campaign>(entity =>
        {
            entity.HasKey(e => e.CampaignId).HasName("PK__Campaign__3F5E8A9912E88FF6");

            entity.Property(e => e.CampaignName).HasMaxLength(200);
            entity.Property(e => e.Channel).HasMaxLength(30);
            entity.Property(e => e.DialerCampaignName).HasMaxLength(200);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.AudienceMode).HasMaxLength(20);
            entity.Property(e => e.LawfulBasis).HasMaxLength(30).HasDefaultValue("NotStated");
            entity.Property(e => e.MessageClass).HasMaxLength(20).HasDefaultValue("Service");
            entity.Property(e => e.Purpose).HasMaxLength(300);
            entity.Property(e => e.IncludeNewCandidates).HasDefaultValue(false);
            entity.Property(e => e.Status)
                .HasMaxLength(30)
                .HasDefaultValue("Draft");

            // Follow-up series. Both are self-references, so cascade is off — deleting
            // a campaign must never take its follow-ups with it.
            entity.HasOne(d => d.SourceCampaign).WithMany()
                .HasForeignKey(d => d.SourceCampaignId)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_Campaigns_SourceCampaign");

            entity.HasIndex(e => e.RootCampaignId).HasDatabaseName("IX_Campaigns_RootCampaignId");

            entity.HasOne(d => d.CreatedByNavigation).WithMany(p => p.Campaigns)
                .HasForeignKey(d => d.CreatedBy)
                .HasConstraintName("FK__Campaigns__Creat__398D8EEE");

            entity.HasOne(d => d.Form).WithMany()
                .HasForeignKey(d => d.FormId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Campaigns_Forms");

            entity.HasOne(d => d.SmsTemplate).WithMany()
                .HasForeignKey(d => d.SmsTemplateId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Campaigns_SMSTemplateMaster");
        });

        modelBuilder.Entity<CampaignRun>(entity =>
        {
            entity.HasKey(e => e.CampaignRunId);
            entity.ToTable("CampaignRuns");
            entity.Property(e => e.Channel).HasMaxLength(20);
            entity.Property(e => e.Status).HasMaxLength(20);
            entity.Property(e => e.LastReferenceId).HasMaxLength(200);
            entity.Property(e => e.StoppedReason).HasMaxLength(1000);
            entity.Property(e => e.LastError).HasMaxLength(1000);
            entity.Property(e => e.LeaseOwner).HasMaxLength(100);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.UpdatedDate).HasDefaultValueSql("(sysutcdatetime())");

            entity.HasOne(d => d.Campaign).WithMany()
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_CampaignRuns_Campaign");
        });

        // Scripts/2026-12-23_BulkSmsFiles.sql.
        modelBuilder.Entity<CampaignSmsFile>(entity =>
        {
            entity.HasKey(e => e.CampaignSmsFileId);
            entity.ToTable("CampaignSmsFiles");
            entity.Property(e => e.Status).HasMaxLength(20);
            entity.Property(e => e.Language).HasMaxLength(10);
            entity.Property(e => e.DltTemplateId).HasMaxLength(100);
            entity.Property(e => e.ProviderCampaignId).HasMaxLength(100);
            entity.Property(e => e.ErrorMessage).HasMaxLength(1000);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasIndex(e => new { e.CampaignRunId, e.FileNumber }, "UX_CampaignSmsFiles_Run_Number").IsUnique();

            entity.HasOne(d => d.CampaignRun).WithMany()
                .HasForeignKey(d => d.CampaignRunId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_CampaignSmsFiles_Run");
        });

        // Scripts/2026-12-16_CampaignSkips.sql.
        modelBuilder.Entity<CampaignSkip>(entity =>
        {
            entity.HasKey(e => e.CampaignSkipId);
            entity.ToTable("CampaignSkips");
            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.Channel).HasMaxLength(30);
            entity.Property(e => e.Reason).HasMaxLength(30);
            entity.Property(e => e.Detail).HasMaxLength(300);
            entity.HasIndex(e => new { e.CampaignId, e.ReferenceId }, "UX_CampaignSkips_Campaign_Reference").IsUnique();
            entity.HasIndex(e => new { e.CampaignId, e.Reason }, "IX_CampaignSkips_Campaign_Reason");
        });

        modelBuilder.Entity<CandidateImport>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.ToTable("CandidateImport");
            entity.Property(e => e.SchemeName).HasColumnName("scheme_name");
            entity.Property(e => e.SubSchemeName).HasColumnName("sub_scheme_name");
            entity.Property(e => e.TrainingType).HasColumnName("training_type");
            entity.Property(e => e.TcId).HasColumnName("tc_id");
            entity.Property(e => e.TpId).HasColumnName("tp_id");
            entity.Property(e => e.TpName).HasColumnName("tp_name");
            entity.Property(e => e.TcName).HasColumnName("tc_name");
            entity.Property(e => e.TcState).HasColumnName("tc_state");
            entity.Property(e => e.TcDistrict).HasColumnName("tc_district");
            entity.Property(e => e.TcCDate).HasColumnName("tc_c_date");
            entity.Property(e => e.QpCode).HasColumnName("qp_code");
            entity.Property(e => e.SectorName).HasColumnName("sector_name");
            entity.Property(e => e.JobRole).HasColumnName("job_role");
            entity.Property(e => e.BatchId).HasColumnName("batch_id");
            entity.Property(e => e.TrackBatch).HasColumnName("track_batch");
            entity.Property(e => e.BatchStartDate).HasColumnName("batch_start_date");
            entity.Property(e => e.BatchEndDate).HasColumnName("batch_end_date");
            entity.Property(e => e.FirstCertifiedDate).HasColumnName("first_certified_date");
            entity.Property(e => e.CandidateId).HasColumnName("candidate_id");
            entity.Property(e => e.CandidateName).HasColumnName("candidate_name");
            entity.Property(e => e.CandidateState).HasColumnName("candidate_state");
            entity.Property(e => e.Gender).HasColumnName("gender");
            entity.Property(e => e.Phone).HasColumnName("phone");
            entity.Property(e => e.PreferredLanguage).HasColumnName("preferred_language");
            entity.Property(e => e.ImportedAt).HasDefaultValueSql("(sysutcdatetime())");
        });

        modelBuilder.Entity<NsdcCandidate>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.ToTable("NsdcCandidates");
            entity.HasIndex(e => new { e.CandidateId, e.BatchId, e.Scheme }).IsUnique();
            entity.Property(e => e.Scheme).HasMaxLength(10);
            entity.Property(e => e.CandidateId).HasMaxLength(100);
            entity.Property(e => e.BatchId).HasMaxLength(100);
            entity.Property(e => e.CanStateId).HasMaxLength(50);
            entity.Property(e => e.Gender).HasMaxLength(50);
            entity.Property(e => e.FirstCertifiedDate).HasMaxLength(50);
            entity.Property(e => e.BatchStartDate).HasMaxLength(50);
            entity.Property(e => e.BatchEndDate).HasMaxLength(50);
            entity.Property(e => e.Fingerprint).HasMaxLength(32);
        });

        modelBuilder.Entity<NsdcSyncRun>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.ToTable("NsdcSyncRuns");
            entity.Property(e => e.Status).HasMaxLength(20);
            entity.Property(e => e.Trigger).HasMaxLength(20);
            entity.Property(e => e.Schemes).HasMaxLength(50);
            entity.Property(e => e.Error).HasMaxLength(2000);
            entity.Property(e => e.States).HasMaxLength(4000);
            entity.Property(e => e.FromDate).HasColumnType("date");
            entity.Property(e => e.ToDate).HasColumnType("date");
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("(sysutcdatetime())");
            // At most one queued and one running sync, even with more than one API server.
            entity.HasIndex(e => e.Status, "UX_NsdcSyncRuns_OneOpen")
                .IsUnique()
                .HasFilter("[Status] IN (N'Queued', N'Running')");
        });

        modelBuilder.Entity<NsdcSyncPart>(entity =>
        {
            entity.HasKey(e => new { e.RunId, e.Scheme, e.State });
            entity.ToTable("NsdcSyncParts");
            entity.Property(e => e.Scheme).HasMaxLength(10);
            entity.Property(e => e.State).HasMaxLength(100);
            entity.Property(e => e.Status).HasMaxLength(20);
            entity.Property(e => e.Error).HasMaxLength(1000);
        });

        modelBuilder.Entity<State>(entity =>
        {
            entity.HasKey(e => e.StateId);
            entity.ToTable("States");
            entity.Property(e => e.StateName).HasMaxLength(100);
            entity.Property(e => e.LanguageCode).HasMaxLength(10);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
        });

        modelBuilder.Entity<SmsTemplateMaster>(entity =>
        {
            entity.HasKey(e => e.TemplateId);
            entity.ToTable("SMSTemplateMaster");
            entity.Property(e => e.TemplateName).HasMaxLength(200);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.Msg91TemplateId).HasMaxLength(100);
            entity.Property(e => e.DltTemplateId).HasMaxLength(100);
            entity.Property(e => e.SenderId).HasMaxLength(20);
            entity.Property(e => e.Msg91Status).HasMaxLength(30);
        });

        modelBuilder.Entity<SmsTemplateLanguage>(entity =>
        {
            entity.HasKey(e => e.TemplateLanguageId);
            entity.ToTable("SMSTemplateLanguage");
            entity.Property(e => e.Language).HasMaxLength(20);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.ProviderTemplateName).HasMaxLength(100);
            entity.Property(e => e.DltTemplateId).HasMaxLength(100);
            entity.HasIndex(e => new { e.TemplateId, e.Language }, "IX_SMSTemplateLanguage_Template_Language");

            entity.HasOne(d => d.Template).WithMany(p => p.SmsTemplateLanguages)
                .HasForeignKey(d => d.TemplateId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_SMSTemplateLanguage_SMSTemplateMaster");
        });

        modelBuilder.Entity<CampaignState>(entity =>
        {
            entity.HasKey(e => new { e.CampaignId, e.StateId });
            entity.ToTable("CampaignStates");

            entity.HasOne(d => d.Campaign).WithMany(p => p.CampaignStates)
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_CampaignStates_Campaigns");

            entity.HasOne(d => d.State).WithMany()
                .HasForeignKey(d => d.StateId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_CampaignStates_States");
        });

        modelBuilder.Entity<CampaignLanguage>(entity =>
        {
            entity.HasKey(e => new { e.CampaignId, e.LanguageCode });
            entity.ToTable("CampaignLanguages");
            entity.Property(e => e.LanguageCode).HasMaxLength(10);

            entity.HasOne(d => d.Campaign).WithMany(p => p.CampaignLanguages)
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_CampaignLanguages_Campaigns");
        });

        modelBuilder.Entity<CampaignSmsTemplate>(entity =>
        {
            entity.HasKey(e => new { e.CampaignId, e.Language });
            entity.ToTable("CampaignSmsTemplates");
            entity.Property(e => e.Language).HasMaxLength(10);

            entity.HasOne(d => d.Campaign).WithMany(p => p.CampaignSmsTemplates)
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_CampaignSmsTemplates_Campaigns");

            entity.HasOne(d => d.Template).WithMany()
                .HasForeignKey(d => d.TemplateId)
                .OnDelete(DeleteBehavior.NoAction)
                .HasConstraintName("FK_CampaignSmsTemplates_Template");
        });

        modelBuilder.Entity<CampaignRecipient>(entity =>
        {
            entity.HasKey(e => e.CampaignRecipientId).HasName("PK__Campaign__74A913BB2B8FA31F");

            // The stand-ins behind a campaign's test SMS are not candidates: they are left out everywhere, except where their
            // own link is opened (FormService) and where they are made (CampaignSmsFileService).
            entity.HasQueryFilter(e => !e.ReferenceId.StartsWith(SIDH_Api.Helpers.TestRecipient.Prefix));

            entity.Property(e => e.DeliveryStatus).HasMaxLength(30);
            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.Token).HasMaxLength(200);
            entity.Property(e => e.Language).HasMaxLength(10);
            entity.Property(e => e.FormLinkCode).HasMaxLength(400);

            // Fast lookups for the token (candidate form access) and recipient dedup. The token index is unique: every
            // form-link code belongs to exactly one recipient (Scripts/2026-12-15_ShortFormLinks.sql).
            entity.HasIndex(e => e.Token, "IX_CampaignRecipients_Token").IsUnique();
            entity.HasIndex(e => new { e.CampaignId, e.ReferenceId }, "IX_CampaignRecipients_Campaign_Reference");

            entity.HasOne(d => d.Campaign).WithMany(p => p.CampaignRecipients)
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK__CampaignR__Campa__3D5E1FD2");
        });

        modelBuilder.Entity<CommunicationProvider>(entity =>
        {
            entity.HasKey(e => e.ProviderId).HasName("PK__Communic__B54C687D14C067E8");

            entity.Property(e => e.ApiKey).HasMaxLength(500);
            entity.Property(e => e.ApiSecret).HasMaxLength(500);
            entity.Property(e => e.BaseUrl).HasMaxLength(500);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.ProviderName).HasMaxLength(100);
            entity.Property(e => e.ProviderType).HasMaxLength(30);
        });

        modelBuilder.Entity<DashboardWidget>(entity =>
        {
            entity.HasKey(e => e.WidgetId).HasName("PK__Dashboar__ADFD30126B200799");

            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.WidgetName).HasMaxLength(100);
        });

        modelBuilder.Entity<Form>(entity =>
        {
            entity.HasKey(e => e.FormId).HasName("PK__Forms__FB05B7DD9AA68AE9");

            entity.Property(e => e.FormName).HasMaxLength(200);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.Version).HasMaxLength(20);
            entity.Property(e => e.HtmlFile).HasMaxLength(260);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
        });

        modelBuilder.Entity<FormField>(entity =>
        {
            entity.HasKey(e => e.FieldId).HasName("PK__FormFiel__C8B6FF074FA42BE4");

            entity.Property(e => e.FieldName).HasMaxLength(100);
            entity.Property(e => e.FieldType).HasMaxLength(50);

            entity.HasOne(d => d.Form).WithMany(p => p.FormFields)
                .HasForeignKey(d => d.FormId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK__FormField__FormI__4316F928");
        });

        modelBuilder.Entity<FormResponse>(entity =>
        {
            entity.HasKey(e => e.ResponseId).HasName("PK__FormResp__1AAA646C9CC0C8C5");

            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.NoticeVersion).HasMaxLength(30);
            entity.Property(e => e.Token).HasMaxLength(200);
            entity.Property(e => e.IpAddress).HasMaxLength(64);
            entity.Property(e => e.UserAgent).HasMaxLength(512);
            entity.Property(e => e.SubmittedBy).HasMaxLength(20);
            entity.Property(e => e.Disposition).HasMaxLength(40);
            entity.Property(e => e.Channel).HasMaxLength(30);
            entity.Property(e => e.AgentId).HasMaxLength(100);
            entity.Property(e => e.CallId).HasMaxLength(100);
            entity.Property(e => e.Language).HasMaxLength(10);
            entity.Property(e => e.SubmittedDate).HasDefaultValueSql("(sysutcdatetime())");

            entity.HasOne(d => d.Campaign).WithMany(p => p.FormResponses)
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK__FormRespo__Campa__46E78A0C");

            entity.HasOne(d => d.Form).WithMany()
                .HasForeignKey(d => d.FormId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_FormResponses_Forms");

            entity.HasOne(d => d.State).WithMany()
                .HasForeignKey(d => d.StateId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_FormResponses_States");
        });

        modelBuilder.Entity<FormResponseDetail>(entity =>
        {
            entity.HasKey(e => e.FormResponseDetailId).HasName("PK_FormResponseDetails");

            entity.Property(e => e.FieldName).HasMaxLength(100);

            entity.HasIndex(e => e.ResponseId, "IX_FormResponseDetails_ResponseId");

            entity.HasOne(d => d.Response).WithMany(p => p.FormResponseDetails)
                .HasForeignKey(d => d.ResponseId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_FormResponseDetails_FormResponses");
        });

        modelBuilder.Entity<Ivrslog>(entity =>
        {
            entity.HasKey(e => e.IvrslogId).HasName("PK__IVRSLogs__58FD8BAA09B78BC6");

            entity.ToTable("IVRSLogs");

            entity.Property(e => e.IvrslogId).HasColumnName("IVRSLogId");
            entity.Property(e => e.CallId).HasMaxLength(200);
            entity.Property(e => e.CallStatus).HasMaxLength(50);
            entity.Property(e => e.RecordingUrl).HasMaxLength(500);
            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.Token).HasMaxLength(200);

            entity.HasOne(d => d.Campaign).WithMany(p => p.Ivrslogs)
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_IVRS_Campaign");
        });

        modelBuilder.Entity<Language>(entity =>
        {
            entity.HasKey(e => e.LanguageId).HasName("PK__Language__B93855AB751F180E");

            entity.Property(e => e.LanguageCode).HasMaxLength(10);
            entity.Property(e => e.LanguageName).HasMaxLength(50);
        });

        modelBuilder.Entity<FormOpen>(entity =>
        {
            entity.HasKey(e => e.FormOpenId);
            entity.ToTable("FormOpens");

            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.DeviceGroup).HasMaxLength(20);
            entity.Property(e => e.UserAgent).HasMaxLength(100);

            entity.HasIndex(e => new { e.CampaignId, e.ReferenceId, e.DeviceGroup }, "UX_FormOpens_Campaign_Reference_Device").IsUnique();

            entity.HasOne(d => d.Campaign).WithMany()
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_FormOpens_Campaigns");
        });

        modelBuilder.Entity<DialerUpload>(entity =>
        {
            entity.HasKey(e => e.UploadId);
            entity.ToTable("DialerUploads");

            entity.Property(e => e.DialerCampaignName).HasMaxLength(200);
            entity.Property(e => e.TransactionId).HasMaxLength(100);
            entity.Property(e => e.Status).HasMaxLength(30);
            entity.Property(e => e.FailedFilePath).HasMaxLength(1000);
            entity.Property(e => e.ErrorMessage).HasMaxLength(1000);
            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");

            // The callback reconciles by transaction id, so it is the lookup key.
            entity.HasIndex(e => e.TransactionId, "IX_DialerUploads_TransactionId");

            entity.HasOne(d => d.Campaign).WithMany(p => p.DialerUploads)
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_DialerUploads_Campaigns");
        });

        modelBuilder.Entity<Permission>(entity =>
        {
            entity.HasKey(e => e.PermissionId).HasName("PK__Permissi__EFA6FB2F76D05AE3");

            entity.HasIndex(e => e.PermissionName, "UQ__Permissi__0FFDA357AB6B7DF5").IsUnique();

            entity.Property(e => e.PermissionName).HasMaxLength(150);
        });

        modelBuilder.Entity<Refreshtoken>(entity =>
        {
            entity.HasKey(e => e.RefreshTokenId).HasName("PK_Refreshtoken");

            entity.ToTable("Refreshtoken");

            entity.Property(e => e.TokenId).HasMaxLength(100);
            entity.Property(e => e.RefreshToken).HasMaxLength(500);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.RevokedReason).HasMaxLength(30);

            entity.HasIndex(e => e.RefreshToken);

            // Checked on every authenticated request by the session validator.
            entity.HasIndex(e => e.TokenId, "IX_Refreshtokens_TokenId");

            entity.HasOne(d => d.User).WithMany()
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_TblRefreshtoken_Users");
        });

        modelBuilder.Entity<Role>(entity =>
        {
            entity.HasKey(e => e.RoleId).HasName("PK__Roles__8AFACE1ADCF1EBE3");

            entity.HasIndex(e => e.RoleName, "UQ__Roles__8A2B616071B94829").IsUnique();

            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.Description).HasMaxLength(255);
            entity.Property(e => e.RoleName).HasMaxLength(100);

            entity.HasMany(d => d.Permissions).WithMany(p => p.Roles)
                .UsingEntity<Dictionary<string, object>>(
                    "RolePermission",
                    r => r.HasOne<Permission>().WithMany()
                        .HasForeignKey("PermissionId")
                        .OnDelete(DeleteBehavior.ClientSetNull)
                        .HasConstraintName("FK__RolePermi__Permi__2C3393D0"),
                    l => l.HasOne<Role>().WithMany()
                        .HasForeignKey("RoleId")
                        .OnDelete(DeleteBehavior.ClientSetNull)
                        .HasConstraintName("FK__RolePermi__RoleI__2B3F6F97"),
                    j =>
                    {
                        j.HasKey("RoleId", "PermissionId").HasName("PK__RolePerm__6400A1A8135C6878");
                        j.ToTable("RolePermissions");
                    });
        });

        modelBuilder.Entity<Setting>(entity =>
        {
            entity.HasKey(e => e.SettingId).HasName("PK__Settings__54372B1DAA3703BC");

            entity.HasIndex(e => e.SettingKey, "UQ__Settings__01E719AD13894657").IsUnique();

            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.SettingKey).HasMaxLength(100);
        });

        modelBuilder.Entity<Smslog>(entity =>
        {
            entity.HasKey(e => e.SmslogId).HasName("PK__SMSLogs__5968248048DDA4E4");

            entity.ToTable("SMSLogs");

            entity.Property(e => e.SmslogId).HasColumnName("SMSLogId");
            entity.Property(e => e.DeliveryStatus).HasMaxLength(50);
            entity.Property(e => e.ErrorMessage).HasMaxLength(1000);
            entity.Property(e => e.MessageId).HasMaxLength(200);
            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.Token).HasMaxLength(200);

            entity.HasOne(d => d.Campaign).WithMany(p => p.Smslogs)
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_SMS_Campaign");
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.UserId).HasName("PK__Users__1788CC4CE376A32D");

            entity.HasIndex(e => e.UserName, "UQ__Users__C9F2845612444D98").IsUnique();

            entity.Property(e => e.CreatedDate).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.Email).HasMaxLength(200);
            entity.Property(e => e.FullName).HasMaxLength(200);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.PasswordHash).HasMaxLength(500);
            entity.Property(e => e.UserName).HasMaxLength(100);

            // Two-step verification (Scripts/2026-10-15_Mfa.sql).
            entity.Property(e => e.MfaEnabled).HasDefaultValue(false);
            entity.Property(e => e.MfaSecret).HasMaxLength(500);

            entity.HasMany(d => d.Roles).WithMany(p => p.Users)
                .UsingEntity<Dictionary<string, object>>(
                    "UserRole",
                    r => r.HasOne<Role>().WithMany()
                        .HasForeignKey("RoleId")
                        .OnDelete(DeleteBehavior.ClientSetNull)
                        .HasConstraintName("FK__UserRoles__RoleI__34C8D9D1"),
                    l => l.HasOne<User>().WithMany()
                        .HasForeignKey("UserId")
                        .OnDelete(DeleteBehavior.ClientSetNull)
                        .HasConstraintName("FK__UserRoles__UserI__33D4B598"),
                    j =>
                    {
                        j.HasKey("UserId", "RoleId").HasName("PK__UserRole__AF2760AD384C4C86");
                        j.ToTable("UserRoles");
                    });
        });

        modelBuilder.Entity<WhatsAppLog>(entity =>
        {
            entity.HasKey(e => e.WhatsAppLogId).HasName("PK__WhatsApp__B2D57E79A669F5E9");

            entity.Property(e => e.DeliveryStatus).HasMaxLength(50);
            entity.Property(e => e.ErrorMessage).HasMaxLength(1000);
            entity.Property(e => e.MessageId).HasMaxLength(200);
            entity.Property(e => e.ReferenceId).HasMaxLength(100);
            entity.Property(e => e.TemplateName).HasMaxLength(100);
            entity.Property(e => e.Token).HasMaxLength(200);

            entity.HasOne(d => d.Campaign).WithMany(p => p.WhatsAppLogs)
                .HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_WA_Campaign");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
