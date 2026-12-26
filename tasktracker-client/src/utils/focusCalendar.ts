import { documentLanguage, type Language } from "../i18n/language";

type Entry = { title: string; start: number; end: number };

function utc(ms: number) {
  const iso = new Date(ms).toISOString();
  if (iso.length !== 24) throw new RangeError("Calendar dates require a four-digit year");
  return iso.slice(0, 19).replace(/[-:]/g, "") + "Z";
}

// A continuation starts with one space, included in its 75 UTF-8 octets.
function fold(line: string) {
  const encoder = new TextEncoder();
  let bytes = 0, result = "";
  for (const char of line) {
    const size = encoder.encode(char).length;
    if (bytes + size > 75) {
      result += "\r\n ";
      bytes = 1;
    }
    result += char;
    bytes += size;
  }
  return result;
}

function summary(title: string) {
  return title.replace(/[\p{Cc}\p{Cs}\p{Zl}\p{Zp}\p{Bidi_Control}]+/gu, " ")
    .trim().replace(/[\\,;]/g, "\\$&");
}

export function buildFocusCalendar(entries: readonly Entry[], includeTitles: boolean,
  language: Language, created: number, nonce: string) {
  if (!entries.length || !/^[a-f0-9]{32}$/.test(nonce)) throw new RangeError("Invalid calendar input");
  const label = language === "tr" ? "Odak süresi" : "Focus block";
  const stamp = utc(created);
  const lines = ["BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//TaskTracker//Focus Plan//EN"];
  entries.forEach(({ title, start, end }, i) => {
    const from = utc(start), to = utc(end);
    if (to <= from) throw new RangeError("Focus blocks must have a positive duration");
    const text = includeTitles ? summary(title) || label : label;
    lines.push("BEGIN:VEVENT", "UID:" + nonce + "-" + i + "@tasktracker.invalid",
      "DTSTAMP:" + stamp, "DTSTART:" + from, "DTEND:" + to, "CLASS:PRIVATE",
      "TRANSP:OPAQUE", fold("SUMMARY:" + text), "END:VEVENT");
  });
  lines.push("END:VCALENDAR", "");
  return lines.join("\r\n");
}

export function downloadCalendar(entries: readonly Entry[], includeTitles: boolean): void {
  const nonce = Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, "0")).join("");
  const calendar = buildFocusCalendar(entries, includeTitles, documentLanguage(), Date.now(), nonce);
  const link = document.createElement("a");
  link.href = URL.createObjectURL(new Blob([calendar], { type: "text/calendar;charset=utf-8" }));
  link.download = "tasktracker-focus.ics";
  document.body.append(link);
  try { link.click(); }
  finally {
    link.remove();
    window.setTimeout(() => URL.revokeObjectURL(link.href), 10000);
  }
}
