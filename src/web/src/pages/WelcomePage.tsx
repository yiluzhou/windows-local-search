import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { ArrowLeft, ArrowRight, Check, Cpu, FolderPlus, Lock, Search, Sparkles } from "lucide-react";
import { api } from "@/api/client";
import { useSaveSettings, useSettings, useStatus } from "@/api/hooks";
import { Button } from "@/components/ui";
import { ModelCard } from "@/components/ModelCard";
import { cn } from "@/lib/utils";

/** First-run wizard: welcome → folders → AI → done. */
export function WelcomePage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const [step, setStep] = useState(0);
  const status = useStatus();
  const settings = useSettings();
  const save = useSaveSettings();
  const suggestions = useQuery({ queryKey: ["root-suggestions"], queryFn: api.rootSuggestions });
  const [busy, setBusy] = useState<string | null>(null);
  // Show the wizard once per session even if it isn't finished.
  useEffect(() => sessionStorage.setItem("ls-welcome-seen", "1"), []);

  const finish = async () => {
    if (settings.data) await save.mutateAsync({ ...settings.data, onboardingDone: true });
    navigate("/");
  };

  const toggleKnown = async (key: string, added: boolean, path: string) => {
    setBusy(key);
    try {
      if (added) {
        const root = status?.roots.find((r) => r.path.toLowerCase() === path.toLowerCase());
        if (root) await api.removeRoot(root.id);
      } else await api.addKnownRoot(key);
      await qc.invalidateQueries({ queryKey: ["root-suggestions"] });
      await qc.invalidateQueries({ queryKey: ["status"] });
    } finally {
      setBusy(null);
    }
  };

  const steps = [
    // 0: welcome
    <div key="w" className="text-center">
      <img src="/logo-256.png" alt="" className="mx-auto mb-6 size-20 rounded-3xl shadow-card" />
      <h1 className="font-[family-name:var(--font-display)] text-4xl font-semibold tracking-tight">{t("welcome.title")}</h1>
      <p className="mx-auto mt-3 max-w-lg text-[15px] leading-relaxed text-muted">{t("welcome.subtitle")}</p>
      <div className="mx-auto mt-8 grid max-w-xl grid-cols-3 gap-3 text-left">
        {[
          { icon: Search, title: "Instant", text: "Names, folders and text inside documents." },
          { icon: Sparkles, title: "AI search", text: "Describe a photo or a document in your own words." },
          { icon: Lock, title: "Private", text: "Runs on your CPU. Nothing leaves this PC." },
        ].map(({ icon: Icon, title, text }) => (
          <div key={title} className="rounded-xl border border-line bg-elevated p-3.5 shadow-soft">
            <Icon className="mb-2 size-5 text-accent" />
            <div className="text-sm font-semibold">{title}</div>
            <div className="mt-0.5 text-xs leading-relaxed text-muted">{text}</div>
          </div>
        ))}
      </div>
      <Button variant="primary" size="lg" className="mt-9" onClick={() => setStep(1)}>
        {t("welcome.start")} <ArrowRight />
      </Button>
    </div>,
    // 1: folders
    <div key="f">
      <h2 className="text-2xl font-semibold">{t("welcome.foldersTitle")}</h2>
      <p className="mt-1 text-sm text-muted">{t("welcome.foldersHint")}</p>
      <div className="mt-6 space-y-2">
        {suggestions.data
          ?.filter((s) => s.exists)
          .map((s) => (
            <button
              key={s.key}
              disabled={busy === s.key}
              onClick={() => void toggleKnown(s.key, s.added, s.path)}
              className={cn(
                "flex w-full items-center gap-3 rounded-xl border p-3.5 text-left transition-colors",
                s.added ? "border-accent/40 bg-accent-soft/50" : "border-line bg-elevated hover:bg-hover",
              )}
            >
              <span className={cn("grid size-6 place-items-center rounded-md border", s.added ? "border-accent bg-accent text-white" : "border-line-strong")}>
                {s.added && <Check className="size-4" />}
              </span>
              <span className="flex-1">
                <span className="block text-sm font-medium">{s.label}</span>
                <span className="block truncate text-xs text-subtle">{s.path}</span>
              </span>
            </button>
          ))}
        {status?.roots
          .filter((r) => !suggestions.data?.some((s) => s.path.toLowerCase() === r.path.toLowerCase()))
          .map((r) => (
            <div key={r.id} className="flex items-center gap-3 rounded-xl border border-accent/40 bg-accent-soft/50 p-3.5">
              <span className="grid size-6 place-items-center rounded-md border border-accent bg-accent text-white">
                <Check className="size-4" />
              </span>
              <span className="flex-1">
                <span className="block text-sm font-medium">{r.label}</span>
                <span className="block truncate text-xs text-subtle">{r.path}</span>
              </span>
            </div>
          ))}
        <Button
          variant="ghost"
          className="w-full justify-start rounded-xl border border-dashed border-line-strong py-6"
          onClick={async () => {
            await api.pickRoot();
            await qc.invalidateQueries({ queryKey: ["status"] });
          }}
        >
          <FolderPlus /> {t("welcome.addOther")}
        </Button>
      </div>
    </div>,
    // 2: AI
    <div key="a">
      <h2 className="text-2xl font-semibold">{t("welcome.aiTitle")}</h2>
      <p className="mt-1 flex items-center gap-1.5 text-sm text-muted">
        <Cpu className="size-4" /> {t("welcome.aiHint")}
      </p>
      <div className="mt-6 space-y-3">
        {status?.models
          .filter((m) => m.purpose === "ImageSearch" || m.purpose === "DocumentSearch")
          .map((m) => (
            <ModelCard key={m.id} model={m} recommended />
          ))}
      </div>
    </div>,
    // 3: done
    <div key="d" className="text-center">
      <div className="mx-auto mb-6 grid size-16 place-items-center rounded-full bg-success/15 text-success">
        <Check className="size-8" />
      </div>
      <h2 className="text-3xl font-semibold">{t("welcome.doneTitle")}</h2>
      <p className="mx-auto mt-2 max-w-md text-[15px] text-muted">{t("welcome.doneHint")}</p>
      <Button variant="primary" size="lg" className="mt-8" onClick={() => void finish()}>
        {t("welcome.finish")} <ArrowRight />
      </Button>
    </div>,
  ];

  return (
    <div className="relative grid min-h-full place-items-center overflow-y-auto px-6 py-12">
      <div className="pointer-events-none absolute inset-0 bg-[radial-gradient(ellipse_at_top,color-mix(in_srgb,var(--ai-from)_16%,transparent),transparent_60%)]" />
      <div className="relative w-full max-w-2xl">
        <div className="animate-fade-in" key={step}>
          {steps[step]}
        </div>
        {step > 0 && step < 3 && (
          <div className="mt-8 flex items-center justify-between">
            <Button variant="ghost" onClick={() => setStep(step - 1)}>
              <ArrowLeft /> {t("welcome.back")}
            </Button>
            <div className="flex gap-1.5">
              {[1, 2, 3].map((i) => (
                <span key={i} className={cn("h-1.5 rounded-full transition-all", i === step ? "w-6 bg-accent" : "w-1.5 bg-line-strong")} />
              ))}
            </div>
            <Button variant="primary" onClick={() => setStep(step + 1)}>
              {step === 2 && !status?.models.some((m) => m.state !== "notinstalled") ? t("welcome.skip") : t("welcome.next")} <ArrowRight />
            </Button>
          </div>
        )}
      </div>
    </div>
  );
}
