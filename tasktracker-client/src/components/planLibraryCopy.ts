import { useLocale } from "../i18n/localeContext";

const en={
  choose:"Saved order preserved", pick:"Select one or more blocks to continue.", clear:"Clear all", all:"Select all",
  back:"Back to timer", title:"Saved plans", current:"Current plan", blocks:"Blocks",
  local:"This browser", privacy:"Only the plan name, task IDs and timings are saved here. Task titles are fetched when you preview a plan.",
  name:"Plan name", placeholder:"e.g. Monday review", save:"Save plan", saved:"Saved", full:"Library full. Delete a saved plan to make room.",
  duplicate:"That name is already in use.", invalid:"Choose a shorter name without control characters.",
  empty:"Add tasks to your focus plan to save them here.", nothing:"Your saved plans will appear here.",
  hint:"Keep a copy of a routine or pick up where you left off with the remaining time on each task.",
  follow:"Keep this copy updated", detail:"Saves changes and time left in this tab until reload, sign-out or the last block is removed.",
  stop:"Stop updating", live:"Updating", remove:"Delete saved plan", confirmDelete:"Delete copy", keep:"Cancel",
  deletePrompt:"Delete this saved copy? The current timer and tasks stay unchanged.",
  checking:"Checking task access…", retry:"Try again", verify:"Couldn’t check every task. Try again before restoring.",
  unavailable:"Unavailable blocks skipped", noAccess:"There are no accessible blocks in this copy.",
  preview:"Preview", reset:"Reset timers", restore:"Restore paused", resume:"Resume now", merge:"Add to plan",
  active:"Your current plan will be replaced. Save it first to keep a copy.",
  paused:"Restore keeps the timer paused. Resume starts the first unfinished block.",
  confirm:"Replace plan", confirmResume:"Replace and resume", cancel:"Cancel", changed:"The available tasks changed. Check the preview again.",
  signIn:"Sign in to save plans.",
  completed:"All timers finished. Reset the timers to run this plan again.",
  mergeHint:"Adds new blocks in order until the plan is full.", done:"Finished",
};
const tr:typeof en={
  choose:"Kayıtlı sıra korunur", pick:"Devam etmek için en az bir süre seçin.", clear:"Seçimi kaldır", all:"Tümünü seç",
  back:"Sayaca dön", title:"Kayıtlı planlar", current:"Geçerli plan", blocks:"Süreler",
  local:"Bu tarayıcı", privacy:"Yalnızca plan adı, görev kimlikleri ve süreler bu tarayıcıya kaydedilir. Görev adları önizleme sırasında alınır.",
  name:"Plan adı", placeholder:"Örn. Pazartesi incelemesi", save:"Planı kaydet", saved:"Kaydedildi", full:"Yer açmak için kayıtlı bir planı silin.",
  duplicate:"Bu ad zaten kullanılıyor.", invalid:"Kontrol karakteri içermeyen daha kısa bir ad seçin.",
  empty:"Buraya kaydetmek için odak planına görev ekleyin.", nothing:"Kayıtlı planlarınız burada görünür.",
  hint:"Sık kullandığınız bir planı saklayın veya her görevde kalan süreyle kaldığınız yerden devam edin.",
  follow:"Bu kopyayı güncel tut", detail:"Sayfa yenilenene, oturum kapanana veya son süre kaldırılana kadar bu sekmedeki değişiklikleri ve kalan süreyi kaydeder.",
  stop:"Güncellemeyi durdur", live:"Güncelleniyor", remove:"Kayıtlı planı sil", confirmDelete:"Kopyayı sil", keep:"İptal",
  deletePrompt:"Bu kopya silinsin mi? Geçerli sayaç ve görevler değişmez.",
  checking:"Görevlere erişim denetleniyor…", retry:"Yeniden dene", verify:"Tüm görevler kontrol edilemedi. Geri yüklemeden önce yeniden deneyin.",
  unavailable:"Erişilemeyen ve atlanan süreler", noAccess:"Bu kopyada erişebileceğiniz süre yok.",
  preview:"Önizle", reset:"Sayaçları sıfırla", restore:"Duraklatılmış yükle", resume:"Şimdi sürdür", merge:"Plana ekle",
  active:"Bu işlem geçerli planın yerini alır. Bir kopyasını saklamak için önce kaydedin.",
  paused:"Geri yükleyince sayaç duraklatılır. Sürdür seçeneği ilk bitmemiş süreyi başlatır.",
  confirm:"Planı değiştir", confirmResume:"Değiştir ve sürdür", cancel:"İptal", changed:"Erişilebilen görevler değişti. Önizlemeyi yeniden kontrol edin.",
  signIn:"Planları kaydetmek için oturum açın.",
  completed:"Tüm süreler doldu. Bu planı tekrar kullanmak için sayaçları sıfırlayın.",
  mergeHint:"Plan dolana kadar yeni süreleri sırayla ekler.", done:"Tamamlandı",
};

export function useLibraryText() {
  return useLocale().language==="tr"?tr:en;
}
