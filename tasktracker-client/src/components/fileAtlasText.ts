import { useLocale } from "../i18n/localeContext";
const en={
  title:"File atlas",open:"Explore files by source, name and revision",files:"Files",repeated:"Repeated names",
  Task:"References",Message:"Discussion",Submission:"Deliveries",all:"All sources",index:"File index",selected:"Selected file",
  search:"Search filenames, people, messages or v2",order:"Order",recent:"Newest first",oldest:"Oldest first",size:"Largest first",name:"Filename",
  pinned:"Pinned file",pin:"Pin to compare",unpin:"Unpin",suggest:"Select another file to compare.",
  compare:"Compare",identical:"Same name",different:"Different names",sameBytes:"Same size",change:"Size difference",
  sameDate:"Same time",later:"later",earlier:"earlier",trail:"Trace name",back:"Return to results",results:"Matches",reset:"Reset",
  empty:"No matching files",previous:"Previous file",next:"Next file",earlierPage:"Previous map",laterPage:"Next map",map:"Map",
  message:"Open message",revision:"Open revision",sameDelivery:"In this delivery",sameMessage:"In this message",
  guide:"Select a crystal or use the arrow keys. Hold Shift to pin the current file as you move.",
  note:"Gold paths join matching names and pinned files. Content is never compared.",
  stale:"The selected file is no longer available.",close:"Close file atlas",unknown:"No linked source in the loaded history.",
  scope:"All sources · oldest first",matchHint:"Search every source for this exact filename.",
  differentType:"Different type",sameType:"Same type",
};
const tr:typeof en={
  title:"Dosya atlası",open:"Dosyaları kaynağa, ada ve sürüme göre keşfedin",files:"Dosyalar",repeated:"Tekrarlanan adlar",
  Task:"Kaynaklar",Message:"Tartışma",Submission:"Teslimler",all:"Tüm kaynaklar",index:"Dosya dizini",selected:"Seçili dosya",
  search:"Dosya, kişi, mesaj veya v2 arayın",order:"Sıralama",recent:"En yeni önce",oldest:"En eski önce",size:"En büyük önce",name:"Dosya adı",
  pinned:"Sabit dosya",pin:"Karşılaştırmak için sabitle",unpin:"Kaldır",suggest:"Karşılaştırmak için başka bir dosya seçin.",
  compare:"Karşılaştır",identical:"Aynı ad",different:"Farklı adlar",sameBytes:"Aynı boyut",change:"Boyut farkı",
  sameDate:"Aynı zaman",later:"sonra",earlier:"önce",trail:"Adı izle",back:"Sonuçlara dön",results:"Eşleşme",reset:"Sıfırla",
  empty:"Eşleşen dosya yok",previous:"Önceki dosya",next:"Sonraki dosya",earlierPage:"Önceki harita",laterPage:"Sonraki harita",map:"Harita",
  message:"Mesajı aç",revision:"Sürümü aç",sameDelivery:"Bu teslimde",sameMessage:"Bu mesajda",
  guide:"Bir kristal seçin veya ok tuşlarını kullanın. Geçişte seçili dosyayı sabitlemek için Shift tuşunu basılı tutun.",
  note:"Altın yollar eşleşen adları ve sabit dosyaları bağlar. İçerikler karşılaştırılmaz.",
  stale:"Seçilen dosya artık kullanılabilir değil.",close:"Dosya atlasını kapat",unknown:"Yüklenen geçmişte bağlantılı kaynak bulunamadı.",
  scope:"Tüm kaynaklar · en eski önce",matchHint:"Bu dosya adını tüm kaynaklarda ara.",
  differentType:"Farklı tür",sameType:"Aynı tür",
};
export function useFileAtlasText(){return useLocale().language==="tr"?tr:en;}
