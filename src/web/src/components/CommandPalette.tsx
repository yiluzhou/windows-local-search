import { useState } from "react";
import { Command } from "cmdk";
import { Dialog } from "radix-ui";
import { useNavigate } from "react-router";
import { useTranslation } from "react-i18next";
import { Copy, FileText, Gauge, History, Home, Images, Moon, Pause, Play, Search, Settings, Sun } from "lucide-react";
import { useQuery } from "@tanstack/react-query";
import { api } from "@/api/client";
import { useStatus } from "@/api/hooks";
import { setTheme } from "@/lib/theme";

/** Ctrl+K: jump anywhere, run a search, or toggle common actions. */
export function CommandPalette({ open, onOpenChange }: { open: boolean; onOpenChange: (v: boolean) => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [value, setValue] = useState("");
  const status = useStatus();
  const home = useQuery({ queryKey: ["home"], queryFn: () => api.home(), enabled: open, staleTime: 30_000 });
  const go = (fn: () => void) => {
    fn();
    onOpenChange(false);
    setValue("");
  };
  const item = "flex cursor-default items-center gap-3 rounded-lg px-3 py-2 text-sm aria-selected:bg-hover [&_svg]:size-4 [&_svg]:text-muted";
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-black/30 backdrop-blur-[2px] animate-fade-in" />
        <Dialog.Content aria-describedby={undefined} className="fixed left-1/2 top-[14vh] z-50 w-[min(640px,92vw)] -translate-x-1/2 overflow-hidden rounded-2xl border border-line bg-elevated shadow-pop animate-fade-in">
          <Dialog.Title className="sr-only">Command palette</Dialog.Title>
          <Command label="Command palette" shouldFilter>
            <div className="flex items-center gap-3 border-b border-line px-4">
              <Search className="size-5 text-muted" />
              <Command.Input
                value={value}
                onValueChange={setValue}
                placeholder={t("search.placeholderShort")}
                className="h-14 flex-1 bg-transparent text-[15px] outline-none placeholder:text-subtle"
              />
            </div>
            <Command.List className="thin-scroll max-h-[50vh] overflow-y-auto p-2">
              <Command.Empty className="px-3 py-6 text-center text-sm text-muted">Press Enter to search for “{value}”</Command.Empty>
              {value.trim() && (
                <Command.Item value={`search ${value}`} onSelect={() => go(() => navigate(`/search?q=${encodeURIComponent(value)}`))} className={item}>
                  <Search /> Search for “{value}”
                </Command.Item>
              )}
              <Command.Group heading="Go to" className="px-1 pb-1 text-xs text-subtle [&_[cmdk-group-heading]]:px-2 [&_[cmdk-group-heading]]:py-1.5">
                <Command.Item onSelect={() => go(() => navigate("/"))} className={item}>
                  <Home /> {t("nav.home")}
                </Command.Item>
                <Command.Item onSelect={() => go(() => navigate("/photos"))} className={item}>
                  <Images /> {t("nav.photos")}
                </Command.Item>
                <Command.Item onSelect={() => go(() => navigate("/documents"))} className={item}>
                  <FileText /> {t("nav.documents")}
                </Command.Item>
                <Command.Item onSelect={() => go(() => navigate("/duplicates"))} className={item}>
                  <Copy /> {t("nav.duplicates")}
                </Command.Item>
                <Command.Item onSelect={() => go(() => navigate("/indexing"))} className={item}>
                  <Gauge /> {t("nav.indexing")}
                </Command.Item>
                <Command.Item onSelect={() => go(() => navigate("/settings"))} className={item}>
                  <Settings /> {t("nav.settings")}
                </Command.Item>
              </Command.Group>
              <Command.Group heading="Actions" className="px-1 pb-1 text-xs text-subtle [&_[cmdk-group-heading]]:px-2 [&_[cmdk-group-heading]]:py-1.5">
                {status?.indexing.paused ? (
                  <Command.Item onSelect={() => go(() => void api.resume())} className={item}>
                    <Play /> {t("indexing.resume")}
                  </Command.Item>
                ) : (
                  <Command.Item onSelect={() => go(() => void api.pause())} className={item}>
                    <Pause /> {t("indexing.pause")}
                  </Command.Item>
                )}
                <Command.Item onSelect={() => go(() => setTheme("dark"))} className={item}>
                  <Moon /> {t("settings.dark")}
                </Command.Item>
                <Command.Item onSelect={() => go(() => setTheme("light"))} className={item}>
                  <Sun /> {t("settings.light")}
                </Command.Item>
              </Command.Group>
              {home.data && home.data.history.length > 0 && (
                <Command.Group heading={t("home.history")} className="px-1 pb-1 text-xs text-subtle [&_[cmdk-group-heading]]:px-2 [&_[cmdk-group-heading]]:py-1.5">
                  {home.data.history.slice(0, 6).map((h) => (
                    <Command.Item key={h} value={`history ${h}`} onSelect={() => go(() => navigate(`/search?q=${encodeURIComponent(h)}`))} className={item}>
                      <History /> {h}
                    </Command.Item>
                  ))}
                </Command.Group>
              )}
            </Command.List>
          </Command>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
