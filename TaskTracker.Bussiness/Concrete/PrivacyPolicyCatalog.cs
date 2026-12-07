using TaskTracker.Core.Entities.Concrete;
using TaskTracker.Core.Localization;
using TaskTracker.Entities.DTOs;

namespace TaskTracker.Bussiness.Concrete;

internal static class PrivacyPolicyCatalog
{
    private static readonly DateTime PolicyPublishedAtUtc = new(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);

    public static string? GetCurrentVersion(string? policyType) => policyType switch
    {
        UserPolicyAcknowledgment.PolicyTermsOfService => UserPolicyAcknowledgment.CurrentTermsVersion,
        UserPolicyAcknowledgment.PolicyPrivacyNotice => UserPolicyAcknowledgment.CurrentPrivacyNoticeVersion,
        UserPolicyAcknowledgment.PolicyMlDataUsage => UserPolicyAcknowledgment.CurrentMlPolicyVersion,
        _ => null
    };

    public static IReadOnlyList<string> AllPolicyTypes { get; } =
    [
        UserPolicyAcknowledgment.PolicyTermsOfService,
        UserPolicyAcknowledgment.PolicyPrivacyNotice,
        UserPolicyAcknowledgment.PolicyMlDataUsage
    ];

    public static IReadOnlyList<PrivacyPolicyDocumentDto> BuildDocuments(
        IReadOnlyList<UserPolicyAcknowledgment> userAcknowledgments,
        string? language)
    {
        var isTurkish = ApplicationLanguage.Normalize(language) == ApplicationLanguage.Turkish;
        return AllPolicyTypes
            .Select(policyType => BuildDocument(policyType, userAcknowledgments, isTurkish)!)
            .ToArray();
    }

    public static PrivacyPolicyDocumentDto? BuildDocument(
        string policyType,
        IReadOnlyList<UserPolicyAcknowledgment> userAcknowledgments,
        bool isTurkish)
    {
        var currentVersion = GetCurrentVersion(policyType);
        if (currentVersion is null)
            return null;

        var history = userAcknowledgments
            .Where(x => x.PolicyType == policyType)
            .OrderByDescending(x => x.AcknowledgedAtUtc)
            .ThenByDescending(x => x.Id)
            .Select(x => new PolicyAcknowledgmentRecordDto(
                x.PolicyType,
                x.PolicyVersion,
                x.AcknowledgedAtUtc,
                x.Source))
            .ToArray();

        var currentAck = history.FirstOrDefault(x => x.PolicyVersion == currentVersion);

        var legalReviewNotice = isTurkish
            ? "Taslak politika metni — hukuki inceleme gerektirir."
            : "Draft policy text — requires legal review before production publication.";

        return policyType switch
        {
            UserPolicyAcknowledgment.PolicyTermsOfService => new PrivacyPolicyDocumentDto(
                policyType,
                currentVersion,
                PolicyPublishedAtUtc,
                true,
                legalReviewNotice,
                isTurkish ? "Kullanım Koşulları" : "Terms of Service",
                isTurkish
                    ? "TaskTracker platformunun çalışma kuralları, hesap sorumlulukları ve temel hizmet koşulları."
                    : "Platform usage rules, account responsibilities, and core service terms for TaskTracker.",
                isTurkish
                    ? new[]
                    {
                        new PrivacyPolicySectionDto("1. Hesap ve Erişim", "Hesabınızı yalnızca yetkili olduğunuz çalışma alanları ve görevler için kullanabilirsiniz. Şifre ve oturum güvenliği kullanıcı sorumluluğundadır."),
                        new PrivacyPolicySectionDto("2. İş Birliği ve Görev Verileri", "Görevler, alt görevler, teslimler ve yorumlar yetkili çalışma alanı üyeleriyle paylaşılır. Hizmet koşulları isteğe bağlı ML eğitim iznini kapsamaz.")
                    }
                    : new[]
                    {
                        new PrivacyPolicySectionDto("1. Account & Access", "You may use your account only for workspaces and tasks you are authorized to access. Credential and session security remain your responsibility."),
                        new PrivacyPolicySectionDto("2. Collaboration & Task Content", "Tasks, subtasks, submissions, and messages are shared with authorized workspace members. Accepting these terms never grants optional ML training consent.")
                    },
                currentAck is not null,
                currentAck?.AcknowledgedAtUtc,
                history),

            UserPolicyAcknowledgment.PolicyPrivacyNotice => new PrivacyPolicyDocumentDto(
                policyType,
                currentVersion,
                PolicyPublishedAtUtc,
                true,
                legalReviewNotice,
                isTurkish ? "Gizlilik Bildirimi" : "Privacy Notice",
                isTurkish
                    ? "TaskTracker'ın hangi kişisel ve operasyonel verileri neden işlediğini, rıza sınırlarını ve haklarınızı açıklar."
                    : "Explains which personal and operational data TaskTracker processes, why it is processed, consent boundaries, and your controls.",
                isTurkish
                    ? new[]
                    {
                        new PrivacyPolicySectionDto("1. Operasyonel Veri İşleme", "Kimlik bilgileri, görev içerikleri, atamalar ve oturum doğrulama kayıtları yalnızca hizmeti sunmak için işlenir."),
                        new PrivacyPolicySectionDto("2. İsteğe Bağlı ML İzni Ayrımı", "Gizlilik Bildirimi'ni onaylamak hesap oluşturma için gereklidir; ancak isteğe bağlı makine öğrenmesi veri toplama izni vermez. ML izinleri görev ve alt görev bazında ayrıca yönetilir.")
                    }
                    : new[]
                    {
                        new PrivacyPolicySectionDto("1. Operational Processing", "Account identity, task records, assignments, and session validation metadata are processed strictly to operate the service."),
                        new PrivacyPolicySectionDto("2. Separation from Optional ML Consent", "Acknowledging this Privacy Notice is required to create an account, and never implies or grants optional ML training consent. ML permissions are managed separately per task or participation period.")
                    },
                currentAck is not null,
                currentAck?.AcknowledgedAtUtc,
                history),

            UserPolicyAcknowledgment.PolicyMlDataUsage => new PrivacyPolicyDocumentDto(
                policyType,
                currentVersion,
                PolicyPublishedAtUtc,
                true,
                legalReviewNotice,
                isTurkish ? "ML ve Veri Kullanım Politikası" : "ML & Data Usage Policy",
                isTurkish
                    ? "İsteğe bağlı makine öğrenmesi veri kümesi oluşturma, katılım dönemi izolasyonu ve geri çekme kurallarını açıklar."
                    : "Explains optional machine-learning dataset generation, participation-period isolation, and consent withdrawal semantics.",
                isTurkish
                    ? new[]
                    {
                        new PrivacyPolicySectionDto("1. Açık ve Bağımsız Rıza", "ML veri kümesi işleme yalnızca açıkça onaylanan görevlerde, iş birliği dönemlerinde ve alt görev katılım dönemlerinde etkinleşir."),
                        new PrivacyPolicySectionDto("2. Geri Çekme ve Tarihsel İzolasyon", "Rıza geri çekildiğinde ilgili dönem veya görev için yeni ML veri kümesi dışa aktarımı durdurulur; geçmiş rıza ve erişim dönemleri değiştirilemez günlüklerde saklanır.")
                    }
                    : new[]
                    {
                        new PrivacyPolicySectionDto("1. Explicit Independent Consent", "ML dataset processing applies only to tasks, collaborative periods, and subtask participation periods where you explicitly grant consent."),
                        new PrivacyPolicySectionDto("2. Withdrawal & Historical Isolation", "Withdrawing consent stops ML dataset inclusion for that scope, while preserving immutable historical consent and working-access epoch records.")
                    },
                currentAck is not null,
                currentAck?.AcknowledgedAtUtc,
                history),

            _ => null
        };
    }

    public static IReadOnlyList<PrivacyDataProcessingCategoryDto> BuildDataProcessingCategories(string? language)
    {
        var isTurkish = ApplicationLanguage.Normalize(language) == ApplicationLanguage.Turkish;

        if (isTurkish)
        {
            return
            [
                new PrivacyDataProcessingCategoryDto(
                    "operational_processing",
                    "Operasyonel Hizmet İşleme",
                    "Hesap kimliği, e-posta doğrulama, görevler, alt görevler, teslimler ve oturum yönetimi verileri.",
                    "TaskTracker uygulamasının temel görev yönetimi ve kimlik doğrulama işlevlerini sağlamak.",
                    false,
                    "Hesap ve görev kayıtları operasyonel bütünlük için saklanır; platformda otomatik süreli silme takvimi henüz yapılandırılmamıştır.",
                    "Temel hizmet için zorunludur; isteğe bağlı değildir."),
                new PrivacyDataProcessingCategoryDto(
                    "optional_ml_training",
                    "İsteğe Bağlı ML Eğitim Veri Kümeleri",
                    "Yalnızca açık rıza verdiğiniz görev veya alt görev katılım dönemlerine ait metin ve planlama verileri.",
                    "Onaylanan kapsamlarda makine öğrenmesi veri kümesi oluşturma ve model geliştirme.",
                    true,
                    "Rıza olayları ve dışa aktarım denetim kayıtları değiştirilemez (append-only) olarak saklanır; otomatik silme süresi henüz tanımlanmamıştır.",
                    "İlgili görev veya alt görev katılım dönemi üzerinden ya da Gizlilik Merkezi'ndeki İzinler bölümünden istediğiniz zaman geri çekebilirsiniz."),
                new PrivacyDataProcessingCategoryDto(
                    "collaborative_task_usage",
                    "İş Birliğine Dayalı Görev ve Katılım Verileri",
                    "Paylaşılan görevlerdeki çalışma erişim dönemleri, alt görev atamaları ve kullanıcıya özgü katılım rızaları.",
                    "Paylaşılan görevlerde yalnızca her katılımcının kendi aktif çalışma ve rıza dönemini izole etmek.",
                    true,
                    "Çalışma erişim dönemleri ve katılım rıza olayları tarihsel doğruluk için değiştirilemez biçimde saklanır; otomatik süre sonu silme henüz yoktur.",
                    "İş birliği veya alt görev katılım iznini Gizlilik Merkezi veya ilgili görev/alt görev detay ekranından geri çekebilirsiniz."),
                new PrivacyDataProcessingCategoryDto(
                    "analytics_processing",
                    "Analitik İşleme",
                    "Transactional Outbox üzerinden ayrı Analitik veritabanına aktarılan rıza ve veri kümesi projeksiyonları.",
                    "Onaylı ML veri kümesi projeksiyonlarını ve geçersizleştirme durumlarını güncel tutmak.",
                    true,
                    "Analitik projeksiyonlar yalnızca geçerli rıza durumunu yansıtacak şekilde güncellenir veya geçersiz kılınır; sabit gün bazlı otomatik silme henüz yapılandırılmamıştır.",
                    "ML rızanızı geri çektiğinizde analitik outbox aracılığıyla ilgili projeksiyonlar geçersiz kılınır."),
                new PrivacyDataProcessingCategoryDto(
                    "security_audit_records",
                    "Güvenlik ve Denetim Kayıtları",
                    "Politika onayları, rıza değişiklik zaman damgaları, dışa aktarım denetim kayıtları ve oturum güvenlik olayları.",
                    "Yetkisiz erişimi önlemek, rıza bütünlüğünü doğrulamak ve değiştirilemez denetim izi sağlamak.",
                    false,
                    "Güvenlik ve denetim kayıtları değiştirilemez günlüklerde saklanır; otomatik saklama/silme süresi henüz yapılandırılmamıştır.",
                    "Güvenlik ve uyumluluk bütünlüğü için zorunludur; isteğe bağlı değildir.")
            ];
        }

        return
        [
            new PrivacyDataProcessingCategoryDto(
                "operational_processing",
                "Operational Service Processing",
                "Account identity, email verification, tasks, subtasks, submissions, and session validation metadata.",
                "Deliver core TaskTracker task management, collaboration, and authentication functionality.",
                false,
                "Operational records are retained for service integrity; automated time-based retention purging is not yet configured in the platform.",
                "Required to operate your account and tasks; not optional."),
            new PrivacyDataProcessingCategoryDto(
                "optional_ml_training",
                "Optional ML Training Datasets",
                "Task and planning content strictly scoped to tasks or participation periods where you explicitly granted ML consent.",
                "Generate ML training datasets only from explicitly consented scopes.",
                true,
                "Consent events and export audits are stored as append-only records; no automated time-based retention purge schedule is configured yet.",
                "Withdraw at any time from the Active Permissions section here or from the task or subtask detail page."),
            new PrivacyDataProcessingCategoryDto(
                "collaborative_task_usage",
                "Collaborative Task & Participation Data",
                "Working-access epochs on shared tasks, subtask assignment periods, and per-participant consent events.",
                "Isolate each participant's active working access and independent ML consent per assignment period.",
                true,
                "Working-access epochs and participation consent events are append-only for auditability; automated retention purging is not yet configured.",
                "Withdraw collaborative or participation-period consent independently without affecting other participants."),
            new PrivacyDataProcessingCategoryDto(
                "analytics_processing",
                "Analytics Processing",
                "Outbox-driven projections into the separate Analytics database reflecting current consent eligibility and invalidations.",
                "Keep ML dataset projections synchronized with consent grants, withdrawals, and assignment periods.",
                true,
                "Analytics projections are updated or invalidated via outbox events; no fixed-duration automated purge schedule is configured yet.",
                "Withdrawing ML consent emits outbox invalidation events to exclude ineligible records from Analytics projections."),
            new PrivacyDataProcessingCategoryDto(
                "security_audit_records",
                "Security & Audit Records",
                "Policy acknowledgments, consent decision timestamps, dataset export audits, and session security events.",
                "Maintain tamper-evident governance, prevent unauthorized access, and verify consent provenance.",
                false,
                "Audit records are retained in append-only tables; automated time-based deletion is not yet configured.",
                "Required for security and governance integrity; not optional.")
        ];
    }
}
