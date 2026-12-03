export type Theme = "system" | "light" | "dark";

const KEY = "ls-theme";

export function getTheme(): Theme {
  const t = localStorage.getItem(KEY);
  return t === "light" || t === "dark" ? t : "system";
}

export function applyTheme(theme: Theme = getTheme()) {
  const dark = theme === "dark" || (theme === "system" && window.matchMedia("(prefers-color-scheme: dark)").matches);
  document.documentElement.classList.toggle("dark", dark);
  // Inside the desktop app window, match the native title bar.
  (window as unknown as { chrome?: { webview?: { postMessage: (m: string) => void } } }).chrome?.webview?.postMessage(dark ? "theme:dark" : "theme:light");
}

export function setTheme(theme: Theme) {
  localStorage.setItem(KEY, theme);
  applyTheme(theme);
}

export function watchSystemTheme() {
  const m = window.matchMedia("(prefers-color-scheme: dark)");
  m.addEventListener("change", () => applyTheme());
}
