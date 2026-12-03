import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useLocation } from "react-router";
import { toast } from "sonner";
import { Info, Monitor, Moon, Sun } from "lucide-react";
import { api } from "@/api/client";
import type { Settings } from "@/api/types";
import { useSaveSettings, useSettings, useStatus } from "@/api/hooks";
import { Button, Card, Segmented, Skeleton, Switch } from "@/components/ui";
import { ModelCard } from "@/components/ModelCard";
import { FoldersCard } from "./IndexingPage";
import { getTheme, setTheme, type Theme } from "@/lib/theme";
import { initI18n } from "@/i18n";

export function SettingsPage() {
  const { t } = useTranslation();
  const { hash } = useLocation();
  const status = useStatus();
  const settings = useSettings();
  const save = useSaveSettings();
  const [theme, setThemeState] = useState<Theme>(getTheme());

  useEffect(() => {
    if (hash) document.getElementById(hash.slice(1))?.scrollIntoView({ behavior: "smooth" });
  }, [hash, settings.data]);

  if (!settings.data || !status) {
    return (
      <div className="mx-auto max-w-3xl space-y-4 p-8">
        <Skeleton className="h-40" />
        <Skeleton className="h-64" />
      </div>
    );
  }
  const s = settings.data;
  const update = (patch: Partial<Settings>) => save.mutate({ ...s, ...patch });
  const models = status.models;
  // Turning on a feature whose model isn't installed starts the download.
  const ensureModel = (purpose: string) => {
    const m = models.find((x) => x.purpose === purpose && x.state !== "installed");
    if (m && m.state !== "downloading") {
      void api.downloadModel(m.id);
      toast(`Downloading ${m.name}`, { description: "You can keep using Local Search meanwhile." });
    }
  };

  return (
    <div className="thin-scroll h-full overflow-y-auto">
      <div className="mx-auto max-w-3xl space-y-8 px-8 py-8">
        <h1 className="font-[family-name:var(--font-display)] text-2xl font-semibold">{t("settings.title")}</h1>

        <Section id="folders" title={t("settings.folders")} hint={t("settings.foldersHint")}>
          <FoldersCard status={status} />
        </Section>

        <Section id="ai" title={t("settings.ai")} hint={t("settings.aiHint")}>
          <div className="space-y-3">
            {models.map((m) => (
              <ModelCard key={m.id} model={m} recommended={m.purpose === "ImageSearch" || m.purpose === "DocumentSearch"} />
            ))}
          </div>
          <Card className="mt-3 divide-y divide-line">
            <ToggleRow
              label={t("settings.ocr")}
              hint={t("settings.ocrHint", { langs: status.ai.ocrLanguages.join(", ") || "—" })}
              checked={s.ocrEnabled}
              onChange={(v) => update({ ocrEnabled: v })}
            />
            <ToggleRow
              label={t("settings.captions")}
              hint={t("settings.captionsHint")}
              checked={s.captionsEnabled}
              onChange={(v) => {
                update({ captionsEnabled: v });
                if (v) ensureModel("Captions");
              }}
            />
            <ToggleRow
              label={t("settings.planner")}
              hint={t("settings.plannerHint")}
              checked={s.plannerEnabled}
              onChange={(v) => {
                update({ plannerEnabled: v });
                if (v) ensureModel("QueryPlanner");
              }}
            />
          </Card>
        </Section>

        <Section id="performance" title={t("settings.performance")}>
          <Card className="flex flex-wrap items-center gap-4 p-4">
            <div className="flex-1">
              <div className="text-sm font-medium">{t("indexing.cpu")}</div>
              <div className="text-xs text-muted">{t(`indexing.${s.cpuBudget === "Eco" ? "ecoHint" : s.cpuBudget === "Max" ? "maxHint" : "balancedHint"}`)}</div>
            </div>
            <Segmented
              value={s.cpuBudget}
              onChange={(v) => update({ cpuBudget: v })}
              options={[
                { value: "Eco", label: t("indexing.eco") },
                { value: "Balanced", label: t("indexing.balanced") },
                { value: "Max", label: t("indexing.max") },
              ]}
            />
          </Card>
        </Section>

        <Section id="appearance" title={t("settings.appearance")}>
          <Card className="divide-y divide-line">
            <div className="flex items-center gap-4 p-4">
              <span className="flex-1 text-sm font-medium">{t("settings.theme")}</span>
              <Segmented
                value={theme}
                onChange={(v) => {
                  setTheme(v);
                  setThemeState(v);
                }}
                options={[
                  { value: "system", label: <Monitor className="size-4" aria-label={t("settings.system")} /> },
                  { value: "light", label: <Sun className="size-4" aria-label={t("settings.light")} /> },
                  { value: "dark", label: <Moon className="size-4" aria-label={t("settings.dark")} /> },
                ]}
              />
            </div>
            <div className="flex items-center gap-4 p-4">
              <span className="flex-1 text-sm font-medium">{t("settings.language")}</span>
              <Segmented
                value={s.language}
                onChange={(v) => {
                  update({ language: v });
                  initI18n(v);
                }}
                options={[
                  { value: "auto", label: t("settings.auto") },
                  { value: "en", label: "English" },
                  { value: "zh", label: "中文" },
                ]}
              />
            </div>
            <ToggleRow label={t("settings.closeToTray")} checked={s.closeToTray} onChange={(v) => update({ closeToTray: v })} />
          </Card>
        </Section>

        <Section id="privacy" title={t("settings.privacy")}>
          <Card className="divide-y divide-line">
            <ToggleRow label={t("settings.saveHistory")} checked={s.saveHistory} onChange={(v) => update({ saveHistory: v })} />
            <div className="flex items-center p-4">
              <span className="flex-1 text-sm">{t("settings.clearHistory")}</span>
              <Button size="sm" onClick={() => void api.clearHistory().then(() => toast.success(t("settings.clearHistory")))}>
                {t("settings.clearHistory")}
              </Button>
            </div>
          </Card>
        </Section>

        <Section id="about" title={t("settings.about")}>
          <Card>
            <div className="flex items-center gap-4 p-4">
              <img src="/logo-256.png" alt="" className="size-10 rounded-xl" />
              <div className="flex-1">
                <div className="text-sm font-semibold">Windows Local Search</div>
                <div className="text-xs text-muted">{t("settings.version", { v: status.version })}</div>
              </div>
              <Info className="size-4 text-subtle" />
            </div>
            <details className="border-t border-line px-4 py-3 text-[13px]">
              <summary className="cursor-pointer text-muted hover:text-fg">Open-source components and model licenses</summary>
              <ul className="mt-3 grid grid-cols-1 gap-x-6 gap-y-1 sm:grid-cols-2">
                {LICENSES.map(([name, license]) => (
                  <li key={name} className="flex justify-between gap-3">
                    <span>{name}</span>
                    <span className="text-subtle">{license}</span>
                  </li>
                ))}
              </ul>
            </details>
          </Card>
        </Section>
      </div>
    </div>
  );
}

const LICENSES: [string, string][] = [
  ["SigLIP 2 base (Google)", "Apache-2.0"],
  ["multilingual-E5 small (Microsoft)", "MIT"],
  ["Florence-2 base (Microsoft)", "MIT"],
  [".NET runtime & ASP.NET Core", "MIT"],
  ["ONNX Runtime", "MIT"],
  ["Hugging Face tokenizers / Tokenizers.DotNet", "Apache-2.0 / MIT"],
  ["LLamaSharp / llama.cpp", "MIT"],
  ["Florence2 (.NET)", "MIT"],
  ["SQLite", "Public domain"],
  ["PdfPig", "Apache-2.0"],
  ["Open XML SDK", "MIT"],
  ["MetadataExtractor", "Apache-2.0"],
  ["Velopack", "MIT"],
  ["WebView2 SDK", "BSD-3-Clause"],
  ["React", "MIT"],
  ["Radix UI", "MIT"],
  ["Tailwind CSS", "MIT"],
  ["TanStack Query & Virtual", "MIT"],
  ["Lucide icons", "ISC"],
  ["i18next", "MIT"],
  ["cmdk · sonner", "MIT"],
];

function Section({ id, title, hint, children }: { id: string; title: string; hint?: string; children: React.ReactNode }) {
  return (
    <section id={id} className="scroll-mt-6">
      <h2 className="text-base font-semibold">{title}</h2>
      {hint && <p className="mb-3 mt-0.5 text-sm text-muted">{hint}</p>}
      {!hint && <div className="mb-3" />}
      {children}
    </section>
  );
}

function ToggleRow({ label, hint, checked, onChange }: { label: string; hint?: string; checked: boolean; onChange: (v: boolean) => void }) {
  const id = `t-${label.replace(/\W+/g, "-")}`;
  return (
    <div className="flex items-center gap-4 p-4">
      <label htmlFor={id} className="flex-1">
        <div className="text-sm font-medium">{label}</div>
        {hint && <div className="mt-0.5 text-xs leading-relaxed text-muted">{hint}</div>}
      </label>
      <Switch id={id} checked={checked} onCheckedChange={onChange} />
    </div>
  );
}
