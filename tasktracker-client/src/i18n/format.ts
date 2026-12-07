import { documentLanguage, type Language } from "./language";

export function formatDate(value: string | Date, options: Intl.DateTimeFormatOptions,
  language: Language = documentLanguage()) {
  const calendarDay = typeof value === "string" && /^\d{4}-\d{2}-\d{2}$/.test(value);
  const date = calendarDay ? new Date(value + "T00:00:00Z") : new Date(value);
  return new Intl.DateTimeFormat(language, calendarDay ? { ...options, timeZone: "UTC" } : options).format(date);
}

export function formatNumber(value: number, options?: Intl.NumberFormatOptions, language = documentLanguage()) {
  return new Intl.NumberFormat(language, options).format(value);
}

export function formatRelativeTime(value: number, unit: Intl.RelativeTimeFormatUnit, language = documentLanguage()) {
  return new Intl.RelativeTimeFormat(language, { numeric: "auto" }).format(value, unit);
}

