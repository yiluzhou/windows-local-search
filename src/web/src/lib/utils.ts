import { clsx, type ClassValue } from "clsx";
import { twMerge } from "tailwind-merge";
import type { Kind, ResultItem, Span } from "@/api/types";

export function cn(...inputs: ClassValue[]) {
  return twMerge(clsx(inputs));
}

export function formatBytes(bytes: number): string {
  if (!Number.isFinite(bytes) || bytes <= 0) return "0 B";
  const units = ["B", "KB", "MB", "GB", "TB"];
  const i = Math.min(units.length - 1, Math.floor(Math.log(bytes) / Math.log(1024)));
  const v = bytes / 1024 ** i;
  return `${v >= 100 || i === 0 ? Math.round(v) : v.toFixed(1)} ${units[i]}`;
}

export function formatNumber(n: number): string {
  return new Intl.NumberFormat().format(n);
}

const rtf = typeof Intl !== "undefined" ? new Intl.RelativeTimeFormat(undefined, { numeric: "auto" }) : null;

export function formatRelative(ms: number): string {
  const diff = ms - Date.now();
  const abs = Math.abs(diff);
  const minute = 60_000,
    hour = 60 * minute,
    day = 24 * hour;
  if (!rtf) return new Date(ms).toLocaleDateString();
  if (abs < hour) return rtf.format(Math.round(diff / minute), "minute");
  if (abs < day) return rtf.format(Math.round(diff / hour), "hour");
  if (abs < 7 * day) return rtf.format(Math.round(diff / day), "day");
  return formatDate(ms);
}

export function formatDate(ms: number, withTime = false): string {
  const d = new Date(ms);
  return withTime
    ? d.toLocaleString(undefined, { year: "numeric", month: "short", day: "numeric", hour: "numeric", minute: "2-digit" })
    : d.toLocaleDateString(undefined, { year: "numeric", month: "short", day: "numeric" });
}

export function itemDate(item: Pick<ResultItem, "taken" | "modified">): number {
  return item.taken ?? item.modified;
}

/** Splits text into plain/highlighted parts from structured spans (never renders HTML). */
export function highlightParts(text: string, spans: Span[]): { text: string; hit: boolean }[] {
  const parts: { text: string; hit: boolean }[] = [];
  let pos = 0;
  for (const s of [...spans].sort((a, b) => a.start - b.start)) {
    if (s.start < pos || s.start >= text.length) continue;
    if (s.start > pos) parts.push({ text: text.slice(pos, s.start), hit: false });
    parts.push({ text: text.slice(s.start, s.start + s.length), hit: true });
    pos = s.start + s.length;
  }
  if (pos < text.length) parts.push({ text: text.slice(pos), hit: false });
  return parts;
}

export const kindLabel: Record<Kind, string> = {
  other: "Other",
  folder: "Folder",
  image: "Image",
  video: "Video",
  audio: "Audio",
  document: "Document",
  spreadsheet: "Spreadsheet",
  presentation: "Presentation",
  code: "Code",
  archive: "Archive",
  executable: "Program",
  email: "Email",
};

/** Shortens a folder path for display: "F:\…\Projects\2019". */
export function shortFolder(path: string, keep = 3): string {
  const parts = path.split("\\").filter(Boolean);
  if (parts.length <= keep + 1) return path;
  return `${parts[0]}\\…\\${parts.slice(-keep).join("\\")}`;
}

export const browserImage = new Set(["jpg", "jpeg", "jpe", "jfif", "png", "gif", "webp", "bmp", "avif", "ico"]);
export const browserVideo = new Set(["mp4", "m4v", "webm", "mov"]);
export const browserAudio = new Set(["mp3", "wav", "ogg", "m4a", "aac", "flac", "opus"]);

export function isMac() {
  return navigator.platform.toLowerCase().includes("mac");
}
