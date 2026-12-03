import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router";
import { History, Sparkles } from "lucide-react";
import type { ResultItem } from "@/api/types";
import { useHome, useRunImageSearch, useStatus } from "@/api/hooks";
import { SearchBar } from "@/components/SearchBar";
import { Thumb, useItemActions } from "@/components/results";
import { FileIcon } from "@/components/FileIcon";
import { Lightbox } from "@/components/Lightbox";
import { Progress } from "@/components/ui";
import { formatNumber, formatRelative, itemDate, shortFolder } from "@/lib/utils";
import { pendingTotal } from "@/app/AppShell";

const EXAMPLES_EN = [
  "two adults holding a baby on a sofa",
  "dog playing on the beach",
  "screenshots with error messages",
  "receipt from a restaurant",
  "slides about neural networks",
  "pdf invoices from 2018",
];
const EXAMPLES_ZH = ["两个大人抱着婴儿坐在沙发上", "海边的日落照片", "去年的发票", "关于神经网络的幻灯片", "截图"];

export function HomePage() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const home = useHome();
  const status = useStatus();
  const [value, setValue] = useState("");
  const [lightbox, setLightbox] = useState<{ items: ResultItem[]; index: number } | null>(null);
  const runImageSearch = useRunImageSearch();
  const actions = useItemActions();

  const hour = new Date().getHours();
  const greeting = hour < 12 ? t("home.greetingMorning") : hour < 18 ? t("home.greetingAfternoon") : t("home.greetingEvening");
  const examples = i18n.language.startsWith("zh") ? EXAMPLES_ZH : EXAMPLES_EN;
  const pending = status ? pendingTotal(status) : 0;
  const total = status ? status.items : 0;
  const progress = status && total > 0 ? Math.round(((status.stages.thumb.done + status.stages.text.done) / Math.max(1, status.stages.thumb.done + status.stages.text.done + status.stages.thumb.pending + status.stages.text.pending)) * 100) : 0;

  const go = (q: string) => navigate(`/search?q=${encodeURIComponent(q)}`);

  return (
    <div className="thin-scroll h-full overflow-y-auto">
      <div className="relative">
        <div className="pointer-events-none absolute inset-x-0 top-0 h-[420px] bg-[radial-gradient(ellipse_at_top,color-mix(in_srgb,var(--ai-from)_14%,transparent),transparent_65%)]" />
        <div className="relative mx-auto flex max-w-3xl flex-col items-center px-6 pb-10 pt-[12vh]">
          <img src="/logo-256.png" alt="" className="mb-5 size-14 rounded-2xl shadow-card" />
          <h1 className="text-center font-[family-name:var(--font-display)] text-[34px] font-semibold tracking-tight">{greeting}</h1>
          <p className="mt-2 text-center text-[15px] text-muted">{t("home.subtitle")}</p>
          <div className="mt-8 w-full">
            <SearchBar
              size="hero"
              value={value}
              autoFocus
              onChange={(v) => {
                setValue(v);
                if (v.trim()) navigate(`/search?q=${encodeURIComponent(v)}`, { replace: false });
              }}
              onSubmit={(v) => v.trim() && go(v)}
              onImage={(f) => {
                void runImageSearch(f);
                navigate("/search?image=1");
              }}
            />
          </div>
          <div className="mt-4 flex flex-wrap justify-center gap-2">
            {examples.map((ex) => (
              <button
                key={ex}
                onClick={() => go(ex)}
                className="inline-flex items-center gap-1.5 rounded-full border border-line bg-elevated px-3 py-1.5 text-[13px] text-muted shadow-soft transition-colors hover:border-accent/40 hover:text-fg"
              >
                <Sparkles className="size-3.5 text-[color:var(--ai-to)]" />
                {ex}
              </button>
            ))}
          </div>
          {status && (
            <button onClick={() => navigate("/indexing")} className="mt-6 flex items-center gap-3 rounded-full px-3 py-1 text-xs text-subtle hover:bg-hover">
              <span>{t("home.indexed", { count: formatNumber(total) as unknown as number })}</span>
              {pending > 0 && !status.indexing.paused && (
                <>
                  <Progress value={progress} ai className="w-24" />
                  <span>{progress}%</span>
                </>
              )}
            </button>
          )}
        </div>
      </div>

      <div className="mx-auto max-w-6xl space-y-10 px-8 pb-16">
        {home.data && home.data.history.length > 0 && (
          <section>
            <SectionTitle icon={<History className="size-4" />}>{t("home.history")}</SectionTitle>
            <div className="flex flex-wrap gap-2">
              {home.data.history.slice(0, 10).map((h) => (
                <button key={h} onClick={() => go(h)} className="rounded-lg border border-line bg-elevated px-3 py-1.5 text-sm hover:bg-hover">
                  {h}
                </button>
              ))}
            </div>
          </section>
        )}

        {home.data && home.data.onThisDay.length > 0 && (
          <section>
            <SectionTitle>{t("home.onThisDay")}</SectionTitle>
            <div className="thin-scroll flex gap-2 overflow-x-auto pb-2">
              {home.data.onThisDay.map((p, i) => (
                <button key={p.id} onClick={() => setLightbox({ items: home.data!.onThisDay, index: i })} className="group relative shrink-0">
                  <Thumb item={p} className="h-40 w-40 transition-transform group-hover:scale-[1.02]" rounded="rounded-xl" />
                  <span className="absolute bottom-1.5 left-1.5 rounded-md bg-black/55 px-1.5 py-0.5 text-[11px] text-white">
                    {new Date(itemDate(p)).getFullYear()}
                  </span>
                </button>
              ))}
            </div>
          </section>
        )}

        {home.data && home.data.recent.length > 0 && (
          <section>
            <SectionTitle>{t("home.recent")}</SectionTitle>
            <div className="grid grid-cols-[repeat(auto-fill,minmax(250px,1fr))] gap-3">
              {home.data.recent.slice(0, 12).map((r) => (
                <button
                  key={r.id}
                  onDoubleClick={() => actions.open(r.id)}
                  onClick={() => (r.kind === "image" || r.kind === "video" ? setLightbox({ items: [r], index: 0 }) : actions.open(r.id))}
                  className="flex items-center gap-3 rounded-xl border border-line bg-elevated p-3 text-left shadow-soft transition-shadow hover:shadow-card"
                >
                  {r.hasThumb ? <Thumb item={r} className="size-11 shrink-0" /> : <FileIcon kind={r.kind} ext={r.ext} />}
                  <div className="min-w-0">
                    <div className="truncate text-sm font-medium">{r.name}</div>
                    <div className="truncate text-xs text-subtle">
                      {formatRelative(r.modified)} · {shortFolder(r.folder, 1)}
                    </div>
                  </div>
                </button>
              ))}
            </div>
          </section>
        )}
      </div>
      {lightbox && <Lightbox items={lightbox.items} index={lightbox.index} onIndex={(i) => setLightbox({ ...lightbox, index: i })} onClose={() => setLightbox(null)} />}
    </div>
  );
}

function SectionTitle({ children, icon }: { children: React.ReactNode; icon?: React.ReactNode }) {
  return (
    <h2 className="mb-3 flex items-center gap-2 text-sm font-semibold text-muted">
      {icon}
      {children}
    </h2>
  );
}
