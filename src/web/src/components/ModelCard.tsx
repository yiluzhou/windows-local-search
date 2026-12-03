import { useTranslation } from "react-i18next";
import { CheckCircle2, Download, FileText, Images, Loader2, MessageSquareText, Wand2 } from "lucide-react";
import { useQueryClient } from "@tanstack/react-query";
import { api } from "@/api/client";
import type { ModelInfo } from "@/api/types";
import { cn, formatBytes } from "@/lib/utils";
import { Button, Progress } from "./ui";

const icons = { ImageSearch: Images, DocumentSearch: FileText, Captions: Wand2, QueryPlanner: MessageSquareText };

/** One downloadable AI model: what it does, size, license and install state. */
export function ModelCard({ model, recommended, compact }: { model: ModelInfo; recommended?: boolean; compact?: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const Icon = icons[model.purpose] ?? Wand2;
  const refresh = () => setTimeout(() => void qc.invalidateQueries({ queryKey: ["status"] }), 300);
  const pct = model.totalBytes > 0 ? (model.downloadedBytes / model.totalBytes) * 100 : 0;
  return (
    <div className={cn("flex gap-4 rounded-xl border p-4", model.state === "installed" ? "border-line bg-elevated" : "border-line bg-elevated")}>
      <div className="grid size-11 shrink-0 place-items-center rounded-xl ai-gradient text-white shadow-soft">
        <Icon className="size-5" />
      </div>
      <div className="min-w-0 flex-1">
        <div className="flex flex-wrap items-center gap-2">
          <h3 className="text-sm font-semibold">{model.name}</h3>
          {recommended && model.state !== "installed" && (
            <span className="rounded-full bg-accent-soft px-2 py-0.5 text-[11px] font-medium text-accent">{t("welcome.recommended")}</span>
          )}
        </div>
        {!compact && <p className="mt-1 text-[13px] leading-relaxed text-muted">{model.description}</p>}
        <p className="mt-1 text-xs text-subtle">
          {formatBytes(model.totalBytes)} · {model.license} · CPU
        </p>
        {model.state === "downloading" && (
          <div className="mt-2.5">
            <Progress value={pct} ai />
            <div className="mt-1 text-xs text-subtle">
              {formatBytes(model.downloadedBytes)} / {formatBytes(model.totalBytes)}
            </div>
          </div>
        )}
        {model.state === "failed" && <p className="mt-1 text-xs text-danger">{model.error}</p>}
      </div>
      <div className="shrink-0 self-center">
        {model.state === "installed" ? (
          <span className="inline-flex items-center gap-1.5 text-sm font-medium text-success">
            <CheckCircle2 className="size-4" /> {t("settings.installed")}
          </span>
        ) : model.state === "downloading" ? (
          <Button size="sm" variant="ghost" onClick={() => void api.cancelModel(model.id).then(refresh)}>
            <Loader2 className="animate-spin" /> {t("settings.cancel")}
          </Button>
        ) : (
          <Button size="sm" variant={recommended ? "ai" : "secondary"} onClick={() => void api.downloadModel(model.id).then(refresh)}>
            <Download /> {model.state === "failed" ? t("settings.retry") : t("settings.download")}
          </Button>
        )}
      </div>
    </div>
  );
}
