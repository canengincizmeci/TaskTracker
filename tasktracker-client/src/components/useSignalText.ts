import { useLocale } from "../i18n/localeContext";

const en={
  title:"Signal map",people:"People", everyone:"Everyone", messages:"Messages", all:"All",questions:"Questions",
  assets:"Files",collection:"Collected",search:"Search messages, people or filenames",pause:"Pause animation",
  play:"Play animation",close:"Close",back:"Previous message",next:"Next message",open:"Show in discussion",
  reset:"Clear filters",choose:"Collect",remove:"Remove",insert:"Add quotes to draft",draft:"Draft length",
  explain:"Select a planet or drag across messages to collect them. The path follows speaking order.",
  context:"See surrounding messages",backToResults:"Back to results",thread:"Original match",
  pauseLength:"Longest gap",before:"Show message before the gap",after:"Show message after the gap",
  shifted:"The visible messages changed. Drag again to collect this range.",
  keys:"← → browse · Shift + ← → collect range · Space toggle · Enter open",
  hint:"Questions contain a question mark. The map covers the latest 100 messages.",
  none:"No matching messages",quote:"Quote preview",clear:"Clear all",only:"Collected here until you leave this task.",
  prompt:"Pick messages to quote together in a reply.",warning:"Shorten your draft or remove a quote to fit.",
  busy:"Finish the current delivery before editing the draft.",limit:"Quotes use the first 220 characters. You can edit before sending.",
  attached:"Attachment",range:"Browse matching messages",jump:"Jump to latest",clearSearch:"Clear search",
};
const tr:typeof en={
  title:"Sinyal haritası",people:"Kişiler",everyone:"Herkes",messages:"Mesaj",all:"Tümü",questions:"Sorular",
  assets:"Dosyalar",collection:"Seçilenler",search:"Mesaj, kişi veya dosya adı ara",pause:"Hareketi durdur",
  play:"Hareketi başlat",close:"Kapat",back:"Önceki mesaj",next:"Sonraki mesaj",open:"Tartışmada göster",
  reset:"Filtreleri temizle",choose:"Seç",remove:"Çıkar",insert:"Alıntıları taslağa ekle",draft:"Taslak uzunluğu",
  explain:"Bir gezegen seçin veya mesajları sürükleyerek toplayın. Rota konuşma sırasını izler.",
  context:"Önceki ve sonraki mesajları gör",backToResults:"Sonuçlara dön",thread:"İlk eşleşme",
  pauseLength:"En uzun ara",before:"Aradan önceki mesajı göster",after:"Aradan sonraki mesajı göster",
  shifted:"Görünen mesajlar değişti. Bu aralığı seçmek için tekrar sürükleyin.",
  keys:"← → gezin · Shift + ← → aralık seçin · Boşluk seçin · Enter açın",
  hint:"Sorular soru işareti içerir. Harita en son 100 mesajı kapsar.",
  none:"Eşleşen mesaj yok",quote:"Alıntı önizlemesi",clear:"Tümünü temizle",only:"Seçimler görevden ayrılana kadar tutulur.",
  prompt:"Yanıtta birlikte alıntılamak istediğiniz mesajları seçin.",warning:"Taslağı kısaltın veya bir alıntıyı çıkarın.",
  busy:"Taslağı düzenlemeden önce mevcut gönderimi tamamlayın.",limit:"İlk 220 karakter alıntılanır. Göndermeden önce düzenleyebilirsiniz.",
  attached:"Ek",range:"Eşleşen mesajlar arasında gezin",jump:"Son mesaja git",clearSearch:"Aramayı temizle",
};
export function useSignalText(){
  return useLocale().language==="tr"?tr:en;
}
