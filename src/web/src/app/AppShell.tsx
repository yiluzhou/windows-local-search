import { useEffect, useState } from "react";
import { NavLink, Outlet, useLocation, useNavigate } from "react-router";
import { useTranslation } from "react-i18next";
import { Copy, FileText, Gauge, Home, Images, Search, Settings } from "lucide-react";
import { useStatus } from "@/api/hooks";
import { api } from "@/api/client";
import { cn } from "@/lib/utils";
import { Tooltip } from "@/components/ui";
import { CommandPalette } from "@/components/CommandPalette";

const nav = [
  { to: "/", icon: Home, key: "home", end: true },
  { to: "/search", icon: Search, key: "search" },
  { to: "/photos", icon: Images, key: "photos" },
  { to: "/documents", icon: FileText, key: "documents" },
  { to: "/duplicates", icon: Copy, key: "duplicates" },
];

export function AppShell() {
  const { t } = useTranslation();
  const status = useStatus();
  const navigate = useNavigate();
  const location = useLocation();
  const [palette, setPalette] = useState(false);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement;
      const typing = target?.tagName === "INPUT" || target?.tagName === "TEXTAREA";
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
        e.preventDefault();
        setPalette(true);
      } else if (e.key === "/" && !typing) {
        e.preventDefault();
        if (!location.pathname.startsWith("/search")) navigate("/search");
        window.dispatchEvent(new CustomEvent("ls-focus-search"));
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [location.pathname, navigate]);

  const busy = !!status && (status.indexing.scanning || pendingTotal(status) > 0) && !status.indexing.paused;
  return (
    <div className="flex h-full">
      <nav className="flex w-[76px] shrink-0 flex-col items-center gap-1 border-r border-line bg-elevated/60 py-3" aria-label="Main">
        <NavLink to="/" className="mb-3" aria-label="Local Search">
          <img src="/logo-256.png" alt="" className="size-9 rounded-xl shadow-soft" />
        </NavLink>
        {nav.map(({ to, icon: Icon, key, end }) => (
          <Tooltip key={to} content={t(`nav.${key}`)} side="right">
            <NavLink
              to={to}
              end={end}
              className={({ isActive }) =>
                cn(
                  "group flex w-[64px] flex-col items-center gap-0.5 rounded-xl py-2 text-[10.5px] font-medium transition-colors",
                  isActive ? "bg-accent-soft text-accent" : "text-muted hover:bg-hover hover:text-fg",
                )
              }
            >
              <Icon className="size-5" />
              <span className="max-w-full truncate px-0.5">{t(`nav.${key}`)}</span>
            </NavLink>
          </Tooltip>
        ))}
        <div className="flex-1" />
        <Tooltip content={t("nav.indexing")} side="right">
          <NavLink
            to="/indexing"
            className={({ isActive }) =>
              cn(
                "relative flex w-[64px] flex-col items-center gap-0.5 rounded-xl py-2 text-[10.5px] font-medium transition-colors",
                isActive ? "bg-accent-soft text-accent" : "text-muted hover:bg-hover hover:text-fg",
              )
            }
          >
            <Gauge className="size-5" />
            <span>{t("nav.indexing")}</span>
            {busy && <span className="absolute right-3 top-1.5 size-2 rounded-full ai-gradient animate-pulse" />}
          </NavLink>
        </Tooltip>
        <Tooltip content={t("nav.settings")} side="right">
          <NavLink
            to="/settings"
            className={({ isActive }) =>
              cn(
                "flex w-[64px] flex-col items-center gap-0.5 rounded-xl py-2 text-[10.5px] font-medium transition-colors",
                isActive ? "bg-accent-soft text-accent" : "text-muted hover:bg-hover hover:text-fg",
              )
            }
          >
            <Settings className="size-5" />
            <span>{t("nav.settings")}</span>
          </NavLink>
        </Tooltip>
      </nav>
      <div className="flex min-w-0 flex-1 flex-col">
        {status?.updateReady && (
          <div className="flex shrink-0 items-center gap-3 border-b border-line bg-accent-soft px-6 py-2 text-sm">
            <span className="flex-1">Version {status.updateReady} is ready to install.</span>
            <button onClick={() => void api.applyUpdate()} className="rounded-lg bg-accent px-3 py-1 text-[13px] font-medium text-accent-fg hover:bg-accent-hover">
              Restart to update
            </button>
          </div>
        )}
        <div className="min-h-0 flex-1">
          <Outlet />
        </div>
      </div>
      <CommandPalette open={palette} onOpenChange={setPalette} />
    </div>
  );
}

export function pendingTotal(s: NonNullable<ReturnType<typeof useStatus>>) {
  return s.stages.thumb.pending + s.stages.embed.pending + s.stages.text.pending + s.stages.ocr.pending + s.stages.textvec.pending;
}
