import { useId } from "react";

export default function MlConsentCheckbox({ checked, disabled, onChange, collaborative = false }: {
  checked: boolean;
  disabled: boolean;
  onChange: (checked: boolean) => void;
  collaborative?: boolean;
}) {
  const description = useId();

  return <div className="task-ml-consent" lang="tr">
    <label>
      <input type="checkbox" name={collaborative ? "collaborativeMlConsent" : "mlConsentGranted"} checked={checked} disabled={disabled}
        aria-describedby={description} onChange={event => onChange(event.currentTarget.checked)} />
      <span>{collaborative
        ? "Bu göreve yaptığım ve yapacağım katkılardan elde edilen yapılandırılmış verilerin, kimlik bilgilerim çıkarılarak makine öğrenmesi modellerini geliştirmek ve değerlendirmek için kullanılmasına izin veriyorum."
        : "Bu görevdeki verilerimin, kimlik bilgilerim ayıklanarak makine öğrenmesi modellerinin geliştirilmesi ve değerlendirilmesi amacıyla kullanılmasına izin veriyorum."}</span>
    </label>
    <p id={description}>{collaborative
      ? "Bu seçim görev erişiminizi etkilemez. İzninizi görev ayarlarından geri çekebilirsiniz. Geri çekme sonraki dışa aktarımlara uygulanır."
      : "Bu izin isteğe bağlıdır. Verileriniz için geçerlidir ve görev ayarlarından geri çekilebilir. Geri çekme, sonraki dışa aktarımlarda geçerli olur."}</p>
  </div>;
}
