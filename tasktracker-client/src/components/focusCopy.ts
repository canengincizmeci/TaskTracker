import { useLocale } from "../i18n/localeContext";

const en = {
  library:"Saved plans", tracking:"Updating saved plan", openLibrary:"Save or restore a plan",
  schedule:"Schedule", adjust:"Set duration", adjustHint:"Drag the dot or use arrow keys to adjust minutes.",
  keyboard:"Use ↑ ↓ on a title to browse. Hold Alt to reorder.", quietKey:"Quiet", playKey:"Play / pause",
  position:"Position", upcoming:"Next", dragTime:"Drag", finishBlock:"Block ends", cancel:"Cancel",
  title:"Focus plan", ready:"Ready", running:"Focusing", paused:"Paused", now:"Now", next:"Next block",
  remaining:"Time left", finish:"Finish around", noTasks:"Solo session", blocks:"Focus blocks",
  complete:"End this block", minute:"min", move:"Move to front", up:"Move earlier", down:"Move later",
  remove:"Remove from plan", size:"Block duration", focus:"Enter quiet mode", exit:"Show plan",
  done:"Block complete", open:"Open task", motion:"Animate the dial", still:"Freeze the dial",
  full:"Plan full. Remove a block to add more.", blocksHelp:"Select a ring segment to bring a task to the front.",
  empty:"Choose work on the dashboard to build a sequence, or use the timer on its own.",
  note:"Save a plan to return to it later. Ending a block leaves the task unchanged.",
  tomorrow:"Tomorrow", plus:"Add five minutes", less:"Subtract five minutes", restart:"Restart",
  start:"Start", drag:"Drag to reorder", progress:"Elapsed", pauseNote:"Pauses the current block."
};
const tr: typeof en = {
  library:"Kayıtlı planlar", tracking:"Kayıt güncelleniyor", openLibrary:"Planı kaydet veya geri yükle",
  schedule:"Program", adjust:"Süreyi ayarla", adjustHint:"Dakikayı ayarlamak için noktayı sürükleyin veya ok tuşlarını kullanın.",
  keyboard:"Başlıklar arasında ↑ ↓ ile gezinin. Sırayı değiştirmek için Alt tuşunu basılı tutun.", quietKey:"Sade", playKey:"Başlat / duraklat",
  position:"Sıra", upcoming:"Sıradaki", dragTime:"Sürükle", finishBlock:"Bitiş", cancel:"İptal",
  title:"Odak planı", ready:"Hazır", running:"Odaklanma", paused:"Duraklatıldı", now:"Şimdi", next:"Sonraki süre",
  remaining:"Kalan süre", finish:"Tahmini bitiş", noTasks:"Bağımsız oturum", blocks:"Odak süreleri",
  complete:"Bu süreyi bitir", minute:"dk", move:"Başa al", up:"Öne taşı", down:"Geri taşı",
  remove:"Plandan çıkar", size:"Odak süresi", focus:"Sade görünüme geç", exit:"Planı göster",
  done:"Süre doldu", open:"Görevi aç", motion:"Hareketi başlat", still:"Hareketi durdur",
  full:"Plan dolu. Eklemek için bir görev çıkarın.", blocksHelp:"Bir görevi başa almak için halkadaki dilimi seçin.",
  empty:"Plan oluşturmak için işlerinizi panodan seçin veya sayacı tek başına kullanın.",
  note:"Daha sonra devam etmek için planı kaydedin. Süreyi bitirmek görevi değiştirmez.",
  tomorrow:"Yarın", plus:"Beş dakika ekle", less:"Beş dakika azalt", restart:"Yeniden başlat",
  start:"Başlat", drag:"Sıralamak için sürükleyin", progress:"Geçen süre", pauseNote:"Mevcut sayacı duraklatır."
};
export function useFocusCopy() {
  const {language} = useLocale();
  return language === "tr" ? tr : en;
}
