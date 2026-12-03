import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { AlertTriangle, FileText, FolderPlus, Images, Pause, Play, RefreshCw, ScanText, Sparkles, Wand2, Folder, Trash2, Cpu, Eye } from "lucide-react";
import { api } from "@/api/client";
import type { Settings, StageStatus, Status } from "@/api/types";
import { useSaveSettings, useSettings, useStatus } from "@/api/hooks";
import { Button, Card, IconButton, Progress, Segmented, Skeleton } from "@/components/ui";
import { cn, formatBytes, formatNumber, formatRelative } from "@/lib/utils";
import { pendingTotal } from "@/app/AppShell";

export function IndexingPage() {
  const { t } = useTranslation();
  const status = useStatus();
  const settings = useSettings();
  const save = useSaveSettings();
  const [showErrors, setShowErrors] = useState(false);
  const errors = useQuery({ queryKey: ["errors"], queryFn: api.errors, enabled: showErrors, refetchInterval: showErrors ? 10_000 : false });

  if (!status) {
    return (
      <div className="mx-auto max-w-5xl space-y-4 p-8">
        <Skeleton className="h-40" />
        <Skeleton className="h-64" />
      </div>
    );
  }

  const pending = pendingTotal(status);
  const s = status.stages;
  const done = s.thumb.done + s.text.done + s.embed.done + s.textvec.done + s.ocr.done;
  const overall = done + pending > 0 ? Math.round((done / (done + pending)) * 100) : 100;
  const idle = !status.indexing.scanning && pending === 0;
  const rate = status.indexing.itemsPerMinute;
  const eta = rate > 0 && pending > 0 ? Math.ceil(pending / rate) : null;

  return (
    <div className="thin-scroll h-full overflow-y-auto">
      <div className="mx-auto max-w-5xl space-y-6 px-8 py-8">
        <div>
          <h1 className="font-[family-name:var(--font-display)] text-2xl font-semibold">{t("indexing.title")}</h1>
          <p className="mt-1 max-w-2xl text-sm text-muted">{t("indexing.subtitle")}</p>
        </div>

        <Card className="overflow-hidden">
          <div className="relative p-6">
            <div className="pointer-events-none absolute inset-0 opacity-[0.07] ai-gradient" />
            <div className="relative flex flex-wrap items-center gap-6">
              <Ring value={overall} paused={status.indexing.paused} idle={idle} />
              <div className="min-w-0 flex-1">
                <div className="text-lg font-semibold">
                  {status.indexing.paused ? t("indexing.paused") : idle ? t("indexing.upToDate") : status.indexing.scanning ? t("indexing.scanning", { root: status.indexing.scanningRoot ?? "" }) : t("indexing.working")}
                </div>
                <div className="mt-1 text-sm text-muted">
                  {formatNumber(status.items)} files · {formatBytes(status.bytes)}
                  {!idle && !status.indexing.paused && rate > 0 && (
                    <>
                      {" "}
                      · {t("indexing.rate", { rate: formatNumber(rate) })}
                      {eta != null && <> · ~{eta < 60 ? `${eta} min` : `${Math.round(eta / 60)} h`} left</>}
                    </>
                  )}
                </div>
                {!idle && status.indexing.inFlight.length > 0 && (
                  <div className="mt-2 truncate text-xs text-subtle">
                    {t("indexing.working_on")}: {status.indexing.inFlight.slice(0, 3).map((f) => f.name).join(" · ")}
                  </div>
                )}
              </div>
              <div className="flex gap-2">
                {status.indexing.paused ? (
                  <Button variant="primary" onClick={() => void api.resume()}>
                    <Play /> {t("indexing.resume")}
                  </Button>
                ) : (
                  <Button onClick={() => void api.pause()}>
                    <Pause /> {t("indexing.pause")}
                  </Button>
                )}
                <IconButton label={t("indexing.rescan")} onClick={() => void api.rescan().then(() => toast.success(t("indexing.rescan")))}>
                  <RefreshCw />
                </IconButton>
              </div>
            </div>
          </div>
        </Card>

        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3">
          <StageCard icon={<Folder />} label={t("indexing.found")} value={status.items} sub={`${formatNumber(status.folders)} folders`} />
          <StageCard icon={<Eye />} label={t("indexing.thumbnails")} stage={s.thumb} />
          <StageCard icon={<Images />} label={t("indexing.photos")} stage={s.embed} ai={status.ai.imageSearch} off={!status.ai.imageSearch} />
          <StageCard icon={<FileText />} label={t("indexing.documents")} stage={s.text} />
          <StageCard icon={<ScanText />} label={t("indexing.ocr")} stage={s.ocr} off={!status.ai.ocr} />
          <StageCard icon={<Sparkles />} label={t("indexing.semantic")} stage={s.textvec} ai={status.ai.documentSearch} off={!status.ai.documentSearch} />
          {status.ai.captions && <StageCard icon={<Wand2 />} label={t("indexing.captions")} stage={s.caption} ai />}
        </div>

        {settings.data && <CpuCard settings={settings.data} onChange={(cpuBudget) => save.mutate({ ...settings.data!, cpuBudget })} />}

        <FoldersCard status={status} />

        <Card>
          <button onClick={() => setShowErrors((v) => !v)} className="flex w-full items-center gap-3 p-4 text-left">
            <AlertTriangle className="size-4 text-warning" />
            <span className="flex-1 text-sm font-medium">{t("indexing.errors")}</span>
            <span className="text-xs text-subtle">{formatNumber(Object.values(s).reduce((n, x) => n + x.failed, 0))}</span>
          </button>
          {showErrors && (
            <div className="border-t border-line p-4">
              {errors.data?.length ? (
                <>
                  <ul className="max-h-72 space-y-1.5 overflow-y-auto text-[13px]">
                    {errors.data.map((e) => (
                      <li key={`${e.itemId}-${e.stage}`} className="flex gap-3">
                        <span className="w-20 shrink-0 text-subtle">{e.stage}</span>
                        <span className="w-56 shrink-0 truncate font-medium">{e.name}</span>
                        <span className="truncate text-muted">{e.message}</span>
                      </li>
                    ))}
                  </ul>
                  <Button size="sm" className="mt-3" onClick={() => void api.retryFailed()}>
                    {t("indexing.retry")}
                  </Button>
                </>
              ) : (
                <p className="text-sm text-muted">{t("indexing.noErrors")}</p>
              )}
            </div>
          )}
        </Card>
      </div>
    </div>
  );
}

function Ring({ value, paused, idle }: { value: number; paused: boolean; idle: boolean }) {
  const r = 34;
  const c = 2 * Math.PI * r;
  return (
    <div className="relative size-[84px] shrink-0">
      <svg viewBox="0 0 84 84" className="size-full -rotate-90">
        <defs>
          <linearGradient id="ring" x1="0" y1="0" x2="1" y2="1">
            <stop offset="0%" stopColor="var(--ai-from)" />
            <stop offset="100%" stopColor="var(--ai-to)" />
          </linearGradient>
        </defs>
        <circle cx="42" cy="42" r={r} fill="none" stroke="var(--bg-sunken)" strokeWidth="8" />
        <circle
          cx="42"
          cy="42"
          r={r}
          fill="none"
          stroke={paused ? "var(--fg-subtle)" : "url(#ring)"}
          strokeWidth="8"
          strokeLinecap="round"
          strokeDasharray={c}
          strokeDashoffset={c * (1 - value / 100)}
          className="transition-[stroke-dashoffset] duration-700"
        />
      </svg>
      <div className="absolute inset-0 grid place-items-center text-[15px] font-semibold">{idle ? "✓" : `${value}%`}</div>
    </div>
  );
}

function StageCard({ icon, label, stage, value, sub, ai, off }: { icon: React.ReactNode; label: string; stage?: StageStatus; value?: number; sub?: string; ai?: boolean; off?: boolean }) {
  const total = stage ? stage.done + stage.pending + stage.failed : 0;
  const pct = stage && total > 0 ? ((stage.done + stage.failed) / total) * 100 : 100;
  return (
    <Card className={cn("p-4", off && "opacity-55")}>
      <div className="flex items-center gap-2 text-sm text-muted [&_svg]:size-4">
        {icon}
        <span className="flex-1">{label}</span>
        {ai && <Sparkles className="size-3.5 text-[color:var(--ai-to)]" />}
      </div>
      <div className="mt-2 text-2xl font-semibold tabular-nums">{formatNumber(value ?? stage?.done ?? 0)}</div>
      {stage ? (
        <>
          <Progress value={pct} ai={ai} className="mt-2" />
          <div className="mt-1.5 flex justify-between text-xs text-subtle">
            <span>{stage.pending > 0 ? `${formatNumber(stage.pending)} to go` : off ? "Off" : "Done"}</span>
            {stage.failed > 0 && <span className="text-warning">{formatNumber(stage.failed)} skipped</span>}
          </div>
        </>
      ) : (
        <div className="mt-1 text-xs text-subtle">{sub}</div>
      )}
    </Card>
  );
}

function CpuCard({ settings, onChange }: { settings: Settings; onChange: (v: Settings["cpuBudget"]) => void }) {
  const { t } = useTranslation();
  return (
    <Card className="flex flex-wrap items-center gap-4 p-4">
      <Cpu className="size-5 text-muted" />
      <div className="min-w-0 flex-1">
        <div className="text-sm font-medium">{t("indexing.cpu")}</div>
        <div className="text-xs text-muted">{t(`indexing.${settings.cpuBudget === "Eco" ? "ecoHint" : settings.cpuBudget === "Max" ? "maxHint" : "balancedHint"}`)}</div>
      </div>
      <Segmented
        value={settings.cpuBudget}
        onChange={onChange}
        options={[
          { value: "Eco", label: t("indexing.eco") },
          { value: "Balanced", label: t("indexing.balanced") },
          { value: "Max", label: t("indexing.max") },
        ]}
      />
    </Card>
  );
}

export function FoldersCard({ status }: { status: Status }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const refresh = () => qc.invalidateQueries({ queryKey: ["status"] });
  return (
    <Card>
      <div className="flex items-center justify-between border-b border-line p-4">
        <h2 className="text-sm font-semibold">{t("indexing.folders")}</h2>
        <Button
          size="sm"
          onClick={async () => {
            const r = await api.pickRoot();
            if (r.path) toast.success(r.path);
            void refresh();
          }}
        >
          <FolderPlus /> {t("indexing.addFolder")}
        </Button>
      </div>
      <ul className="divide-y divide-line">
        {status.roots.map((r) => (
          <li key={r.id} className="flex items-center gap-3 px-4 py-3">
            <Folder className={cn("size-5", r.exists ? "text-amber-500" : "text-subtle")} />
            <div className="min-w-0 flex-1">
              <div className="truncate text-sm font-medium">{r.label}</div>
              <div className="truncate text-xs text-subtle">
                {r.path}
                {r.lastScan ? ` · scanned ${formatRelative(r.lastScan)}` : ""}
                {!r.exists && " · not available"}
              </div>
            </div>
            <IconButton
              label={t("indexing.remove")}
              size="iconSm"
              onClick={async () => {
                if (!confirm(`Stop indexing “${r.label}”? Its index entries will be removed (your files are not touched).`)) return;
                await api.removeRoot(r.id);
                void refresh();
              }}
            >
              <Trash2 />
            </IconButton>
          </li>
        ))}
        {status.roots.length === 0 && <li className="px-4 py-6 text-center text-sm text-muted">No folders yet.</li>}
      </ul>
    </Card>
  );
}
