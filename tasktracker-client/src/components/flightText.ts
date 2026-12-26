import { useLocale } from "../i18n/localeContext";

const en={
  real:"Clock scale",longest:"Longest gap",gapHint:"Longest interval between adjacent events shown",switchScale:"Space events by elapsed time",
  title:"Flight recorder",all:"All events",people:"Team changes",status:"Status changes",reviews:"Review cycle",
  team:"Everyone",latest:"Latest",event:"Event",order:"Event order",forward:"Next event",back:"Previous event",
  start:"Replay",pause:"Pause",freeze:"Freeze motion",animate:"Animate",pin:"Pin event",unpin:"Clear pin",range:"Between pins",
  duration:"Elapsed",actors:"People active",decisions:"Decisions",changes:"Changes requested",actions:"Events",
  hint:"Drag through events. Pin one to measure the interval to another.",empty:"No matching events.",reset:"Reset filters",
  open:"Show in recorder",review:"Review time",match:"Trace review",rev:"Open revision",
  catchUp:"Since my last action",joint:"Messages in this interval",show:"Open in discussion",attachment:"Attachment",
  pair:"Review window",pairs:"Matched reviews",median:"Median",over:"Above target",extra:"Time over target",
  simulation:"Try a review target",windowHint:"Submission to decision for each matching pair in the loaded history. Includes nights and weekends. Times above target are added across pairs.",
  fastest:"Longest first",target:"Target hours",trace:"Inspect this review",scope:"All loaded activity",go:"Jump to event",
  choice:"Selected event",live:"Follow latest event",filter:"Filter events",move:"Move to another event to compare.",
  reply:"Decision",original:"Submission",collapsed:"Show history list",expand:"Show recorder",clear:"Clear interval",
};
const tr:typeof en={
  real:"Zaman ölçeği",longest:"En uzun ara",gapHint:"Gösterilen ardışık olaylar arasındaki en uzun süre",switchScale:"Olayları geçen süreye göre yerleştir",
  title:"Uçuş kaydı",all:"Tüm olaylar",people:"Ekip değişiklikleri",status:"Durum değişiklikleri",reviews:"İnceleme döngüsü",
  team:"Herkes",latest:"En son",event:"Olay",order:"Olay sırası",forward:"Sonraki olay",back:"Önceki olay",
  start:"Oynat",pause:"Duraklat",freeze:"Hareketi durdur",animate:"Canlandır",pin:"Olayı sabitle",unpin:"Sabitlemeyi kaldır",range:"Seçili aralık",
  duration:"Geçen süre",actors:"Etkin kişi",decisions:"Kararlar",changes:"Düzeltme istekleri",actions:"Olaylar",
  hint:"Olaylar arasında sürükleyin. Süreyi ölçmek için bir olayı sabitleyip diğerine geçin.",empty:"Eşleşen olay yok.",reset:"Filtreleri sıfırla",
  open:"Kayıtta göster",review:"İnceleme süresi",match:"İncelemeyi izle",rev:"Sürümü aç",
  catchUp:"Son işlemimden beri",joint:"Bu aralıktaki mesajlar",show:"Tartışmada aç",attachment:"Ek",
  pair:"İnceleme aralığı",pairs:"Eşleşen incelemeler",median:"Ortanca",over:"Hedefi aşan",extra:"Hedef aşımı",
  simulation:"İnceleme süresi hedefini dene",windowHint:"Yüklü geçmişte eşleşen her teslimden karara kadar geçen süre. Geceler ve hafta sonları dahildir. Hedefi aşan süreler toplanır.",
  fastest:"En uzun süre önce",target:"Hedef saat",trace:"Bu incelemeyi incele",scope:"Yüklü tüm etkinlikler",go:"Olaya git",
  choice:"Seçili olay",live:"En son olayı izle",filter:"Olayları filtrele",move:"Karşılaştırmak için başka bir olaya geçin.",
  reply:"Karar",original:"Teslim",collapsed:"Geçmiş listesini göster",expand:"Kaydı göster",clear:"Aralığı temizle",
};
export function useFlightText(){return useLocale().language==="tr"?tr:en;}
