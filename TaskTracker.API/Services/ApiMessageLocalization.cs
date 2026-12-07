using System.Globalization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using TaskTracker.Core.Localization;
using TaskTracker.Bussiness.Constanst;
using TaskTracker.Entities.DTOs;
using ServiceResult = TaskTracker.Core.Utilities.Results.Result;

namespace TaskTracker.API.Services;

public sealed class ApiMessageLocalization : IResultFilter
{
    private static readonly Dictionary<string, (string English, string Turkish)> Messages = new(StringComparer.Ordinal)
    {
        ["Yetkiniz Yok"] = ("You do not have permission to perform this action.", "Bu işlemi yapma yetkiniz yok."),
        ["Veri bulunamadı"] = ("The requested record was not found.", "İstenen kayıt bulunamadı."),
        ["Veri başarıyla eklendi"] = ("The record was created.", "Kayıt oluşturuldu."),
        ["Veri başarıyla güncellendi"] = ("The record was updated.", "Kayıt güncellendi."),
        ["Veri başarıyla silindi"] = ("The record was deleted.", "Kayıt silindi."),
        ["Email doğrulandı giriş yapabilirsiniz"] = ("Email verified. You can sign in.", "E-posta doğrulandı. Oturum açabilirsiniz."),
        ["Email or password is incorrect."] = ("Email or password is incorrect.", "E-posta veya parola yanlış."),
        ["Verify your email before signing in. You can request another code."] = ("Verify your email before signing in. You can request another code.", "Oturum açmadan önce e-postanızı doğrulayın. Yeni bir kod isteyebilirsiniz."),
        ["If these details can be registered, a verification code will be sent."] = ("If these details can be registered, a verification code will be sent.", "Bu bilgilerle kayıt yapılabiliyorsa bir doğrulama kodu gönderilir."),
        ["The verification code is invalid or expired. Check the latest email or request a new code."] = ("The verification code is invalid or expired. Check the latest email or request a new code.", "Doğrulama kodu geçersiz veya süresi dolmuş. Son e-postayı kontrol edin veya yeni bir kod isteyin."),
        ["If an eligible account exists, password recovery instructions have been sent."] = ("If an eligible account exists, password recovery instructions have been sent.", "Uygun bir hesap varsa parola kurtarma talimatları gönderildi."),
        ["Password changed successfully. Please sign in again."] = ("Password changed successfully. Please sign in again.", "Parola değiştirildi. Lütfen yeniden oturum açın."),
        ["Password has been reset successfully. Please sign in again."] = ("Password has been reset successfully. Please sign in again.", "Parola sıfırlandı. Lütfen yeniden oturum açın."),
        ["Current password is incorrect."] = ("Current password is incorrect.", "Mevcut parola yanlış."),
        ["New password must be different from the current password."] = ("New password must be different from the current password.", "Yeni parola mevcut paroladan farklı olmalıdır."),
        ["Invalid or expired password reset code."] = ("Invalid or expired password reset code.", "Parola sıfırlama kodu geçersiz veya süresi dolmuş."),
        ["Invalid or expired password reset token."] = ("Invalid or expired password reset token.", "Parola sıfırlama bağlantısı geçersiz veya süresi dolmuş."),
        ["Password reset code verified."] = ("Password reset code verified.", "Parola sıfırlama kodu doğrulandı."),
        ["If this account needs verification, check your inbox and spam folder for a code. If nothing arrives, wait a moment and try again."] = ("If this account needs verification, check your inbox and spam folder for a code. If nothing arrives, wait a moment and try again.", "Bu hesabın doğrulanması gerekiyorsa gelen kutunuzu ve spam klasörünüzü kontrol edin. Kod gelmezse biraz bekleyip tekrar deneyin."),
        ["The subtask changed. Refresh and retry."] = ("The subtask changed. Refresh and retry.", "Alt görev değişti. Yenileyip tekrar deneyin."),
        ["The parent task is locked for subtask changes."] = ("The parent task is locked for subtask changes.", "Ana görev, alt görev değişikliklerine kapalı."),
        ["The subtask is in a state that does not allow this action."] = ("The subtask is in a state that does not allow this action.", "Alt görevin mevcut durumu bu işleme izin vermiyor."),
        ["Resource identifiers must be positive."] = ("Resource identifiers must be positive.", "Kaynak kimlikleri pozitif olmalıdır."),
        ["This submission is no longer actionable."] = ("This submission is no longer actionable.", "Bu teslim üzerinde artık işlem yapılamıyor."),
        ["Task share invitation has already been sent."] = ("Task share invitation has already been sent.", "Görev daveti zaten gönderilmiş."),
        ["Task share invitation sent successfully."] = ("Task share invitation sent successfully.", "Görev daveti gönderildi."),
        ["Invitation not found."] = ("Invitation not found.", "Davet bulunamadı."),
        ["This invitation has expired."] = ("This invitation has expired.", "Bu davetin süresi doldu."),
        ["You have already responded to this invitation."] = ("You have already responded to this invitation.", "Bu daveti zaten yanıtladınız."),
        ["Task invitation accepted successfully."] = ("Task invitation accepted successfully.", "Görev daveti kabul edildi."),
        ["Task invitation rejected successfully."] = ("Task invitation rejected successfully.", "Görev daveti reddedildi."),
        ["Invalid task permission."] = ("Invalid task permission.", "Görev izni geçersiz."),
        ["Participant removed."] = ("Participant removed.", "Katılımcı kaldırıldı."),
        ["File scanning is unavailable. Try again later."] = ("File scanning is unavailable. Try again later.", "Dosya taraması kullanılamıyor. Daha sonra tekrar deneyin."),
        ["Discussion file uploads are unavailable."] = ("Discussion file uploads are unavailable.", "Tartışmaya dosya yükleme şu anda kullanılamıyor."),
        ["Subtask delivery file uploads are unavailable."] = ("Subtask delivery file uploads are unavailable.", "Alt görev teslimi için dosya yükleme şu anda kullanılamıyor."),
        ["This delivery identifier was already used for a different message."] = ("This delivery identifier was already used for a different message.", "Bu gönderim kimliği daha önce başka bir mesaj için kullanıldı."),
        ["Notification not found."] = ("Notification not found.", "Bildirim bulunamadı."),
        ["Choose English or Turkish."] = ("Choose English or Turkish.", "İngilizce veya Türkçe seçin."),
        ["Check the registration fields and try again."] = ("Check the registration fields and try again.", "Kayıt alanlarını kontrol edip tekrar deneyin."),
        ["Sign-in could not be completed. Please try again."] = ("Sign-in could not be completed. Please try again.", "Oturum açılamadı. Lütfen tekrar deneyin."),
        ["The task changed. Refresh and retry."] = ("The task changed. Refresh and retry.", "Görev değişti. Yenileyip tekrar deneyin."),
        ["The task or invitation changed. Refresh and retry."] = ("The task or invitation changed. Refresh and retry.", "Görev veya davet değişti. Yenileyip tekrar deneyin."),
        ["The invitation change could not be saved. Refresh and retry."] = ("The invitation change could not be saved. Refresh and retry.", "Davet değişikliği kaydedilemedi. Yenileyip tekrar deneyin."),
        ["Due date must be today or later."] = ("Due date must be today or later.", "Teslim tarihi bugün veya daha sonrası olmalıdır."),
        ["Due date must be today or later when changed."] = ("Due date must be today or later when changed.", "Teslim tarihi değiştirildiğinde bugün veya daha sonrası olmalıdır."),
        ["Delegated work requires submission and review."] = ("Delegated work requires submission and review.", "Atanan işin önce teslim edilip incelenmesi gerekir."),
        ["Working access cannot be reduced while an assigned subtask is under review."] = ("Working access cannot be reduced while an assigned subtask is under review.", "Atanan alt görev incelemedeyken çalışma erişimi azaltılamaz."),
        ["Access cannot be removed while an assigned subtask is under review."] = ("Access cannot be removed while an assigned subtask is under review.", "Atanan alt görev incelemedeyken erişim kaldırılamaz."),
        ["A member with an assigned subtask under review cannot be removed."] = ("A member with an assigned subtask under review cannot be removed.", "İncelemedeki bir alt göreve atanmış üye kaldırılamaz."),
        ["Only a pending invitation can be cancelled."] = ("Only a pending invitation can be cancelled.", "Yalnızca bekleyen davetler iptal edilebilir."),
        ["Participant not found."] = ("Participant not found.", "Katılımcı bulunamadı."),
        ["Permission is already set."] = ("Permission is already set.", "Bu izin zaten verilmiş."),
        ["Assignee must be an active member of this workspace."] = ("Assignee must be an active member of this workspace.", "Atanan kişi bu çalışma alanının etkin bir üyesi olmalıdır."),
        ["Assignee must be the owner or an accepted collaborator with Edit access."] = ("Assignee must be the owner or an accepted collaborator with Edit access.", "Görev, sahibine veya daveti kabul etmiş düzenleme yetkili bir iş birlikçiye atanabilir."),
        ["Task is already assigned to this user."] = ("Task is already assigned to this user.", "Görev zaten bu kullanıcıya atanmış."),
        ["Task assigned successfully."] = ("Task assigned successfully.", "Görev atandı."),
        ["Task unassigned successfully."] = ("Task unassigned successfully.", "Görev ataması kaldırıldı."),
        ["Task details cannot be changed in the current state."] = ("Task details cannot be changed in the current state.", "Görevin mevcut durumunda ayrıntılar değiştirilemez."),
        ["Responsibility cannot be changed in the current state."] = ("Responsibility cannot be changed in the current state.", "Mevcut durumda görev sorumluluğu değiştirilemez."),
        ["This submission was already reviewed."] = ("This submission was already reviewed.", "Bu teslim daha önce incelendi."),
        ["Submission approved."] = ("Submission approved.", "Teslim onaylandı."),
        ["Changes requested."] = ("Changes requested.", "Değişiklik istendi."),
        ["Choose up to 20 distinct users using one assignment field."] = ("Choose up to 20 distinct users using one assignment field.", "Tek bir atama alanında en fazla 20 farklı kullanıcı seçin."),
        ["The selected user is ineligible for subtask responsibility."] = ("The selected user is ineligible for subtask responsibility.", "Seçilen kullanıcı bu alt göreve atanamaz."),
        ["Choose eligible participants. The owner can only be assigned alone."] = ("Choose eligible participants. The owner can only be assigned alone.", "Atanmaya uygun katılımcıları seçin. Görev sahibi yalnızca tek başına atanabilir."),
        ["Explain why these assignment obligations are being removed."] = ("Explain why these assignment obligations are being removed.", "Bu atama yükümlülüklerinin neden kaldırıldığını açıklayın."),
        ["Use the participant assignment endpoint for this subtask."] = ("Use the participant assignment endpoint for this subtask.", "Bu alt görevde atamaları katılımcı atama işlemiyle yönetin."),
        ["Explain why the assignment is being removed in up to 1000 characters."] = ("Explain why the assignment is being removed in up to 1000 characters.", "Atamanın neden kaldırıldığını en fazla 1.000 karakterle açıklayın."),
        ["The collaborative ML consent policy changed. Refresh and review it before giving consent."] = ("The collaborative ML consent policy changed. Refresh and review it before giving consent.", "İşbirlikli ML izin politikası değişti. İzin vermeden önce yenileyip politikayı inceleyin."),
        ["The ML consent policy changed. Refresh and review it before giving consent."] = ("The ML consent policy changed. Refresh and review it before giving consent.", "ML izin politikası değişti. İzin vermeden önce yenileyip politikayı inceleyin."),
        ["The participation ML consent policy changed. Refresh and review it before giving consent."] = ("The participation ML consent policy changed. Refresh and review it before giving consent.", "Katılım ML izin politikası değişti. İzin vermeden önce yenileyip politikayı inceleyin."),
        ["Participation consent can only be granted for an active assignment period."] = ("Participation consent can only be granted for an active assignment period.", "Katılım izni yalnızca etkin bir atama dönemi için verilebilir."),
        ["A participation consent decision and a valid subtask version are required."] = ("A participation consent decision and a valid subtask version are required.", "Katılım izni seçimi ve geçerli bir alt görev sürümü gereklidir."),
        ["A participation consent decision is required."] = ("A participation consent decision is required.", "Katılım izni seçimi zorunludur."),
        [TaskTracker.Bussiness.Concrete.TaskMlDatasetManager.ExportTemporarilyUnavailable] = (TaskTracker.Bussiness.Concrete.TaskMlDatasetManager.ExportTemporarilyUnavailable, "İzin veya görev kayıtları şu anda güncellendiği için veri seti dışa aktarımı tutarlı bir kilit alamadı. Kısa süre sonra yeniden deneyin."),
        ["Choose View or Edit access."] = ("Choose View or Edit access.", "Görüntüleme veya düzenleme iznini seçin."),
        ["Username is required."] = ("Username is required.", "Kullanıcı adı zorunludur."),
        ["The owner is not a removable participant."] = ("The owner is not a removable participant.", "Görev sahibi katılımcı listesinden kaldırılamaz."),
        ["The current assignee's working access cannot be reduced while the task is under review."] = ("The current assignee's working access cannot be reduced while the task is under review.", "Görev incelemedeyken atanan kişinin çalışma erişimi azaltılamaz."),
        ["The task owner cannot be removed."] = ("The task owner cannot be removed.", "Görev sahibi kaldırılamaz."),
        ["Participants cannot be removed while a task is under review."] = ("Participants cannot be removed while a task is under review.", "Görev incelemedeyken katılımcılar kaldırılamaz."),
        ["A consent decision and a valid task version are required."] = ("A consent decision and a valid task version are required.", "İzin seçimi ve geçerli bir görev sürümü gereklidir."),
        ["A task under review cannot be unassigned."] = ("A task under review cannot be unassigned.", "İncelemedeki görevin ataması kaldırılamaz."),
        ["Task is already unassigned."] = ("Task is already unassigned.", "Görev zaten atanmamış."),
        ["Task must be Pending for this action."] = ("Task must be Pending for this action.", "Bu işlem için görevin başlamamış olması gerekir."),
        ["Delegated work will be completed through submission and review."] = ("Delegated work will be completed through submission and review.", "Atanan iş, teslim ve inceleme tamamlandığında biter."),
        ["Only pending or in-progress personal work can be completed."] = ("Only pending or in-progress personal work can be completed.", "Yalnızca başlamamış veya devam eden kişisel işler tamamlanabilir."),
        ["Resolve all active subtasks before completing the parent task."] = ("Resolve all active subtasks before completing the parent task.", "Ana görevi tamamlamadan önce etkin alt görevleri sonuçlandırın."),
        ["Only pending, in-progress, or in-review tasks can be cancelled."] = ("Only pending, in-progress, or in-review tasks can be cancelled.", "Yalnızca başlamamış, devam eden veya incelemedeki görevler iptal edilebilir."),
        ["Only completed or cancelled tasks can be reopened."] = ("Only completed or cancelled tasks can be reopened.", "Yalnızca tamamlanmış veya iptal edilmiş görevler yeniden açılabilir."),
        ["The task owner is no longer an active workspace member."] = ("The task owner is no longer an active workspace member.", "Görev sahibi artık çalışma alanının etkin bir üyesi değil."),
        ["The task assignee is no longer an active workspace member."] = ("The task assignee is no longer an active workspace member.", "Atanan kişi artık çalışma alanının etkin bir üyesi değil."),
        ["Only in-progress delegated work can be submitted."] = ("Only in-progress delegated work can be submitted.", "Yalnızca devam eden atanmış işler teslim edilebilir."),
        ["Submission must contain 1–10000 characters of nonblank text."] = ("Submission must contain 1–10000 characters of nonblank text.", "Teslim, 1 ile 10.000 karakter arasında boş olmayan metin içermelidir."),
        ["The task was submitted by another request. Refresh and retry."] = ("The task was submitted by another request. Refresh and retry.", "Görev başka bir istekle teslim edildi. Yenileyip tekrar deneyin."),
        ["Review decision must be Approved or ChangesRequested."] = ("Review decision must be Approved or ChangesRequested.", "İnceleme sonucunda onay veya değişiklik isteği seçilmelidir."),
        ["This submission is old, reviewed, or no longer actionable."] = ("This submission is old, reviewed, or no longer actionable.", "Bu teslim eski, incelenmiş veya artık işlem yapılamıyor."),
        ["This task is inactive or completed/cancelled and cannot receive participants."] = ("This task is inactive or completed/cancelled and cannot receive participants.", "Bu görev etkin değil veya tamamlanmış ya da iptal edilmiş. Katılımcı eklenemez."),
        ["Workspace tasks use Workspace membership and cannot be shared directly."] = ("Workspace tasks use Workspace membership and cannot be shared directly.", "Çalışma alanı görevlerine üyelik üzerinden erişilir. Bu görevler doğrudan paylaşılamaz."),
        ["Kullanıcı bulunamadı"] = ("User not found.", "Kullanıcı bulunamadı"),
        [WorkspaceMessages.NotFound] = (WorkspaceMessages.NotFound, "Çalışma alanı bulunamadı."),
        [WorkspaceMessages.MemberNotFound] = (WorkspaceMessages.MemberNotFound, "Çalışma alanı üyesi bulunamadı."),
        [WorkspaceMessages.InvitationNotFound] = (WorkspaceMessages.InvitationNotFound, "Çalışma alanı daveti bulunamadı."),
        [WorkspaceMessages.NameRequired] = (WorkspaceMessages.NameRequired, "Çalışma alanı adı zorunludur ve en fazla 150 karakter olabilir."),
        [WorkspaceMessages.CannotInviteSelf] = (WorkspaceMessages.CannotInviteSelf, "Kendinizi bir çalışma alanına davet edemezsiniz."),
        [WorkspaceMessages.AlreadyMember] = (WorkspaceMessages.AlreadyMember, "Bu kullanıcı zaten çalışma alanının etkin bir üyesi."),
        [WorkspaceMessages.PendingInvitationExists] = (WorkspaceMessages.PendingInvitationExists, "Bu kullanıcı için bekleyen bir çalışma alanı daveti zaten var."),
        [WorkspaceMessages.InvitationExpired] = (WorkspaceMessages.InvitationExpired, "Bu çalışma alanı davetinin süresi doldu."),
        [WorkspaceMessages.InvitationAlreadyResponded] = (WorkspaceMessages.InvitationAlreadyResponded, "Bu çalışma alanı daveti zaten sonuçlandırıldı."),
        [WorkspaceMessages.OwnerCannotBeRemoved] = (WorkspaceMessages.OwnerCannotBeRemoved, "Çalışma alanı sahibi kaldırılamaz."),
        [WorkspaceMessages.OwnerCannotChangeOwnRole] = (WorkspaceMessages.OwnerCannotChangeOwnRole, "Çalışma alanı sahibinin rolü değiştirilemez."),
        [WorkspaceMessages.InvalidRoleChange] = (WorkspaceMessages.InvalidRoleChange, "Yalnızca üye ile yönetici arasında rol değiştirilebilir."),
        [WorkspaceMessages.MembershipInactive] = (WorkspaceMessages.MembershipInactive, "Çalışma alanı üyeliği zaten etkin değil."),
        [WorkspaceMessages.ActiveTaskResponsibility] = (WorkspaceMessages.ActiveTaskResponsibility, "Bu üye etkin bir çalışma alanı görevinin sahibi veya atanan kişisi."),
        [WorkspaceMessages.ConcurrentChange] = (WorkspaceMessages.ConcurrentChange, "Çalışma alanı değişti. Yenileyip tekrar deneyin."),
        [WorkspaceMessages.ConflictingState] = (WorkspaceMessages.ConflictingState, "Çalışma alanı değişti veya bu işlemle çakışıyor. Yenileyip tekrar deneyin."),
        [WorkspaceMessages.Created] = (WorkspaceMessages.Created, "Çalışma alanı oluşturuldu."),
        [WorkspaceMessages.Renamed] = (WorkspaceMessages.Renamed, "Çalışma alanının adı değiştirildi."),
        [WorkspaceMessages.InvitationCreated] = (WorkspaceMessages.InvitationCreated, "Çalışma alanı daveti oluşturuldu."),
        [WorkspaceMessages.InvitationAccepted] = (WorkspaceMessages.InvitationAccepted, "Çalışma alanı daveti kabul edildi."),
        [WorkspaceMessages.InvitationRejected] = (WorkspaceMessages.InvitationRejected, "Çalışma alanı daveti reddedildi."),
        [WorkspaceMessages.InvitationCancelled] = (WorkspaceMessages.InvitationCancelled, "Çalışma alanı daveti iptal edildi."),
        [WorkspaceMessages.MemberRemoved] = (WorkspaceMessages.MemberRemoved, "Üye çalışma alanından kaldırıldı."),
        [WorkspaceMessages.RoleChanged] = (WorkspaceMessages.RoleChanged, "Çalışma alanı üyesinin rolü değiştirildi."),
        ["A subtask version is required."] = ("A subtask version is required.", "Alt görev sürümü zorunludur."),
        ["Files can only be added separately to your own legacy message in this task."] = ("Files can only be added separately to your own legacy message in this task.", "Dosyayı ayrı olarak yalnızca bu görevdeki kendi eski biçimli mesajınıza ekleyebilirsiniz."),
        ["The submission or subtask changed. Reload the current revision before uploading."] = ("The submission or subtask changed. Reload the current revision before uploading.", "Teslim veya alt görev değişti. Yüklemeden önce güncel sürümü yeniden açın."),
        ["The task changed before the upload finished. Check the current revision and try again."] = ("The task changed before the upload finished. Check the current revision and try again.", "Yükleme tamamlanmadan görev değişti. Güncel sürümü kontrol edip tekrar deneyin."),
        ["Files can only be attached to your current unreviewed subtask submission."] = ("Files can only be attached to your current unreviewed subtask submission.", "Dosya yalnızca henüz incelenmemiş güncel alt görev tesliminize eklenebilir."),
        ["Files can only be attached to your current unreviewed submission revision."] = ("Files can only be attached to your current unreviewed submission revision.", "Dosya yalnızca henüz incelenmemiş güncel teslim sürümünüze eklenebilir."),
        ["Discussion and submission evidence is immutable."] = ("Discussion and submission evidence is immutable.", "Tartışma ve teslim kanıtları değiştirilemez."),
        ["Choose a non-empty file."] = ("Choose a non-empty file.", "Boş olmayan bir dosya seçin."),
        ["The filename is invalid or too long."] = ("The filename is invalid or too long.", "Dosya adı geçersiz veya çok uzun."),
        ["A nonnegative subtask version is required."] = ("A nonnegative subtask version is required.", "Sıfır veya daha büyük bir alt görev sürümü gereklidir."),
        ["A delivery identifier is required."] = ("A delivery identifier is required.", "Gönderim kimliği zorunludur."),
        ["Write a delivery summary or attach at least one file."] = ("Write a delivery summary or attach at least one file.", "Bir teslim özeti yazın veya en az bir dosya ekleyin."),
        ["The files exceed the maximum submission size."] = ("The files exceed the maximum submission size.", "Dosyalar en yüksek teslim boyutunu aşıyor."),
        ["The files exceed the configured submission size limit."] = ("The files exceed the configured submission size limit.", "Dosyalar belirlenen teslim boyutunu aşıyor."),
        ["The files exceed the maximum message size."] = ("The files exceed the maximum message size.", "Dosyalar en yüksek mesaj boyutunu aşıyor."),
        ["The files exceed the configured message size limit."] = ("The files exceed the configured message size limit.", "Dosyalar belirlenen mesaj boyutunu aşıyor."),
        ["Remove duplicate files before submitting."] = ("Remove duplicate files before submitting.", "Teslim etmeden önce yinelenen dosyaları kaldırın."),
        ["Remove duplicate files before sending the message."] = ("Remove duplicate files before sending the message.", "Mesajı göndermeden önce yinelenen dosyaları kaldırın."),
        ["Message text must contain at most 4000 characters."] = ("Message text must contain at most 4000 characters.", "Mesaj metni en fazla 4.000 karakter olabilir."),
        ["Write a message or attach at least one file."] = ("Write a message or attach at least one file.", "Bir mesaj yazın veya en az bir dosya ekleyin."),
        ["This delivery identifier was already used for a different submission."] = ("This delivery identifier was already used for a different submission.", "Bu gönderim kimliği daha önce farklı bir teslim için kullanıldı."),
        ["Policy document was not found."] = ("Policy document was not found.", "Politika belgesi bulunamadı."),
        ["Policy acknowledgment recorded."] = ("Policy acknowledgment recorded.", "Politika onayı kaydedildi."),
        ["This policy version has already been acknowledged."] = ("This policy version has already been acknowledged.", "Bu politika sürümü zaten onaylanmış."),
        ["Policy type is required."] = ("Policy type is required.", "Politika türü zorunludur."),
        ["Unsupported policy type."] = ("Unsupported policy type.", "Desteklenmeyen politika türü."),
        ["Policy version is required."] = ("Policy version is required.", "Politika sürümü zorunludur."),
        ["Policy version does not match the current active policy version."] = ("Policy version does not match the current active policy version.", "Politika sürümü geçerli etkin politika sürümüyle eşleşmiyor."),
        ["You must accept the current Terms of Service to register."] = ("You must accept the current Terms of Service to register.", "Kayıt olmak için geçerli Kullanım Koşullarını kabul etmelisiniz."),
        ["You must acknowledge the current Privacy Notice to register."] = ("You must acknowledge the current Privacy Notice to register.", "Kayıt olmak için geçerli Gizlilik Bildirimini onaylamalısınız."),
        ["Personal data export request was not found."] = ("Personal data export request was not found.", "Kişisel veri dışa aktarma isteği bulunamadı."),
        ["Daily personal data export request limit reached. Please try again later."] = ("Daily personal data export request limit reached. Please try again later.", "Günlük kişisel veri dışa aktarma istek sınırına ulaşıldı. Lütfen daha sonra tekrar deneyin."),
        ["Personal data export archive is not ready for download."] = ("Personal data export archive is not ready for download.", "Kişisel veri dışa aktarma arşivi henüz indirmeye hazır değil."),
        ["Personal data export archive has expired."] = ("Personal data export archive has expired.", "Kişisel veri dışa aktarma arşivinin süresi doldu."),
        ["Only pending personal data export requests can be cancelled."] = ("Only pending personal data export requests can be cancelled.", "Yalnızca bekleyen kişisel veri dışa aktarma istekleri iptal edilebilir."),
        ["Personal data export request queued."] = ("Personal data export request queued.", "Kişisel veri dışa aktarma isteği sıraya alındı."),
        ["An active personal data export request is already queued."] = ("An active personal data export request is already queued.", "Etkin bir kişisel veri dışa aktarma isteği zaten sırada."),
        ["Personal data export request cancelled."] = ("Personal data export request cancelled.", "Kişisel veri dışa aktarma isteği iptal edildi."),
        ["Product analytics preference updated."] = ("Product analytics preference updated.", "Ürün analitiği tercihi güncellendi."),
        ["One or more analytics events failed validation."] = ("One or more analytics events failed validation.", "Bir veya daha fazla analitik olayı doğrulamadan geçemedi."),
        ["EventId must be a non-empty UUID."] = ("EventId must be a non-empty UUID.", "EventId boş olmayan bir UUID olmalıdır."),
        ["Unsupported product analytics schema version."] = ("Unsupported product analytics schema version.", "Desteklenmeyen ürün analitiği şema sürümü."),
        ["Event stream is not allowed for client ingestion."] = ("Event stream is not allowed for client ingestion.", "Bu olay akışı istemci gönderimi için izinli değil."),
        ["Unsupported or mismatched product analytics event type."] = ("Unsupported or mismatched product analytics event type.", "Desteklenmeyen veya uyumsuz ürün analitiği olay türü."),
        ["Client ingestion source must be web_client."] = ("Client ingestion source must be web_client.", "İstemci gönderim kaynağı web_client olmalıdır."),
        ["Event timestamp is outside the allowed ingestion window."] = ("Event timestamp is outside the allowed ingestion window.", "Olay zaman damgası izin verilen alım penceresinin dışında."),
        ["At least one analytics event is required."] = ("At least one analytics event is required.", "En az bir analitik olayı gereklidir."),
        ["Analytics batch size cannot exceed 25 events."] = ("Analytics batch size cannot exceed 25 events.", "Analitik toplu gönderimi en fazla 25 olay içerebilir."),
    };

    private static readonly string ReopeningLimit = $"Reopening a completed task requires a reason of up to {TaskTracker.Core.Entities.Concrete.TaskActivity.MaxReopeningReasonLength} characters.";

    internal static bool IsTurkish => ApplicationLanguage.IsTurkish(CultureInfo.CurrentUICulture.Name);

    public static string? Text(string? value)
    {
        if (value == ReopeningLimit && ApplicationLanguage.IsTurkish(CultureInfo.CurrentUICulture.Name))
            return $"Tamamlanmış bir görevi yeniden açmak için en fazla {TaskTracker.Core.Entities.Concrete.TaskActivity.MaxReopeningReasonLength} karakterlik bir gerekçe girin.";
        if (value is null || !Messages.TryGetValue(value, out var pair)) return value;
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            ApplicationLanguage.Turkish => pair.Turkish,
            ApplicationLanguage.English => pair.English,
            _ => value
        };
    }

    public static void ConfigureResultMessage(JsonTypeInfo info)
    {
        if (typeof(ServiceResult).IsAssignableFrom(info.Type))
        {
            var message = info.Properties.FirstOrDefault(property => property.Name.Equals("message", StringComparison.OrdinalIgnoreCase));
            if (message is not null) message.Get = result => Text(((ServiceResult)result).Message);
        }
        else if (info.Type == typeof(TaskInvitationDto))
        {
            var reason = info.Properties.FirstOrDefault(property => property.Name.Equals("unavailableReason", StringComparison.OrdinalIgnoreCase));
            if (reason is not null) reason.Get = result => Text(((TaskInvitationDto)result).UnavailableReason);
        }
    }

    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is ObjectResult { Value: string value } result)
            result.Value = Text(value);
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}
