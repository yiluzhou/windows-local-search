import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate, useSearchParams } from "react-router";
import { FileSearch, Images, ImageUp, Info, Sparkles, X } from "lucide-react";
import { api, type SearchParams } from "@/api/client";
import type { Chip, ResultItem, SearchResponse } from "@/api/types";
import { useDebounced, useImageSearchState, useItem, useMediaQuery, useRunImageSearch, useSearch, useSearchPages, useSimilar } from "@/api/hooks";
import { SearchBar, type SearchBarHandle } from "@/components/SearchBar";
import { PlanChips } from "@/components/PlanChips";
import { ImageGrid, ResultRow, Thumb } from "@/components/results";
import { Lightbox } from "@/components/Lightbox";
import { PreviewPane } from "@/components/PreviewPane";
import { Button, EmptyState, Select, Skeleton } from "@/components/ui";
import { cn, formatNumber } from "@/lib/utils";

type Tab = "all" | "images" | "documents" | "videos" | "other";
const TAB_KINDS: Record<Exclude<Tab, "all">, string> = {
  images: "image",
  documents: "document,spreadsheet,presentation",
  videos: "video",
  other: "code,archive,audio,email,folder,other,executable",
};
const isVisual = (r: ResultItem) => r.kind === "image" || r.kind === "video";

export function SearchPage() {
  const { t } = useTranslation();
  const [params, setParams] = useSearchParams();
  const navigate = useNavigate();
  const q = params.get("q") ?? "";
  const tab = (params.get("tab") as Tab) ?? "all";
  const similarId = params.get("similar") ? Number(params.get("similar")) : null;
  const imageMode = params.get("image") === "1";
  const drop = params.get("drop") ?? "";
  const sort = params.get("sort") ?? "";
  const refine = params.get("refine") === "1";
  const [input, setInput] = useState(q);
  const bar = useRef<SearchBarHandle>(null);
  const listRef = useRef<HTMLDivElement>(null);
  const wide = useMediaQuery("(min-width: 1180px)");
  const [selected, setSelected] = useState<ResultItem | null>(null);
  const [lightbox, setLightbox] = useState<{ items: ResultItem[]; index: number } | null>(null);
  const [dragging, setDragging] = useState(false);

  // Keep the input in sync when navigating (history, links).
  useEffect(() => setInput(q), [q]);

  // Search as you type (debounced URL update).
  useEffect(() => {
    if (input === q) return;
    const h = window.setTimeout(() => {
      const next = new URLSearchParams();
      if (input.trim()) next.set("q", input);
      if (tab !== "all") next.set("tab", tab);
      setParams(next, { replace: true });
    }, 180);
    return () => window.clearTimeout(h);
  }, [input]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    const focus = () => bar.current?.focus();
    window.addEventListener("ls-focus-search", focus);
    return () => window.removeEventListener("ls-focus-search", focus);
  }, []);

  const base: SearchParams | null = similarId || imageMode ? null : { q, drop, sort, refine, limit: 120 };
  const rules = useSearch(base);
  // Natural-language requests: show instant rule-based results, then let the local LLM refine them
  // once typing pauses (or immediately when "Understand better" is clicked).
  const settled = useDebounced(q, 1100) === q;
  const autoRefine = !!rules.data?.canRefine && settled && !refine;
  const refined = useSearch(base && (autoRefine || refine) ? { ...base, refine: true } : null);
  const all = refined.data && (autoRefine || refine) ? refined : rules;
  const thinking = (autoRefine || refine) && refined.isFetching;
  const tabParams: SearchParams | null = base && tab !== "all" ? { ...base, kind: TAB_KINDS[tab], refine: !!refined.data || undefined } : null;
  const paged = useSearchPages(tabParams, tab === "images" || tab === "videos" ? 150 : 60);
  const similar = useSimilar(similarId);
  const similarItem = useItem(similarId);
  const runImageSearch = useRunImageSearch();
  const imageState = useImageSearchState();

  const onImage = useCallback(
    (file: File) => {
      void runImageSearch(file);
      navigate("/search?image=1");
    },
    [runImageSearch, navigate],
  );

  const response: SearchResponse | undefined = similarId ? similar.data : imageMode ? imageState?.data : all.data;
  const tabResults = useMemo(() => paged.data?.pages.flatMap((p) => p.results) ?? [], [paged.data]);
  const results = tab === "all" || similarId || imageMode ? response?.results ?? [] : tabResults;
  const loading = similarId ? similar.isLoading : imageMode ? !!imageState?.pending : tab === "all" ? all.isLoading : paged.isLoading;
  const fetching = rules.isFetching || paged.isFetching || thinking;
  const plan = all.data?.plan;
  const terms = useMemo(() => plan?.terms ?? [], [plan]);
  const ai = !!plan && (plan.isNatural || plan.chips.some((c) => c.type === "semantic") && plan.terms.length > 1);

  const counts = useMemo(() => {
    const k = new Map((all.data?.facets.kinds ?? []).map((f) => [f.key, f.count]));
    const sum = (keys: string) => keys.split(",").reduce((n, key) => n + (k.get(key) ?? 0), 0);
    return {
      all: all.data?.total ?? 0,
      images: sum(TAB_KINDS.images),
      documents: sum(TAB_KINDS.documents),
      videos: sum(TAB_KINDS.videos),
      other: sum(TAB_KINDS.other),
    };
  }, [all.data]);

  const setTab = (next: Tab) => {
    const p = new URLSearchParams(params);
    if (next === "all") p.delete("tab");
    else p.set("tab", next);
    setParams(p, { replace: true });
    setSelected(null);
  };

  const update = (key: string, value: string | null) => {
    const p = new URLSearchParams(params);
    if (value) p.set(key, value);
    else p.delete(key);
    setParams(p, { replace: true });
  };

  const onDrop = (type: Chip["type"]) => {
    const set = new Set(drop.split(",").filter(Boolean));
    set.add(type);
    update("drop", [...set].join(","));
  };

  const openItem = (item: ResultItem, list: ResultItem[]) => {
    if (isVisual(item)) {
      const visual = list.filter(isVisual);
      setLightbox({ items: visual, index: Math.max(0, visual.findIndex((x) => x.id === item.id)) });
    } else {
      setSelected(item);
    }
  };

  // Keyboard navigation over the document list.
  const moveSelection = (delta: number) => {
    const list = results.filter((r) => !isVisual(r));
    if (list.length === 0) return;
    const i = selected ? list.findIndex((r) => r.id === selected.id) : -1;
    const next = list[Math.max(0, Math.min(list.length - 1, i + delta))]!;
    setSelected(next);
    listRef.current?.querySelector(`[data-id="${next.id}"]`)?.scrollIntoView({ block: "nearest" });
  };
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (lightbox) return;
      const inInput = (e.target as HTMLElement)?.tagName === "INPUT";
      if (e.key === "ArrowDown" && !inInput) (e.preventDefault(), moveSelection(1));
      else if (e.key === "ArrowUp" && !inInput) (e.preventDefault(), moveSelection(-1));
      else if (e.key === "Enter" && !inInput && selected) void api.open(selected.id);
      else if (e.key === "Escape" && selected && !inInput) setSelected(null);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  });

  const notices = response?.notices ?? [];
  const showPane = selected && !isVisual(selected);

  return (
    <div
      className="flex h-full min-h-0"
      onDragOver={(e) => {
        if ([...e.dataTransfer.items].some((i) => i.type.startsWith("image/"))) {
          e.preventDefault();
          setDragging(true);
        }
      }}
      onDragLeave={(e) => e.currentTarget === e.target && setDragging(false)}
      onDrop={(e) => {
        e.preventDefault();
        setDragging(false);
        const f = [...e.dataTransfer.files].find((x) => x.type.startsWith("image/"));
        if (f) onImage(f);
      }}
    >
      <div className="flex min-w-0 flex-1 flex-col">
        <header className="z-10 shrink-0 space-y-3 border-b border-line bg-bg/85 px-6 pb-3 pt-4 backdrop-blur">
          <SearchBar
            ref={bar}
            value={input}
            onChange={setInput}
            onSubmit={(v) => setParams(v.trim() ? { q: v } : {}, { replace: false })}
            onImage={onImage}
            onArrowDown={() => moveSelection(1)}
            ai={ai}
            busy={fetching && !loading}
            autoFocus
          />
          {similarId || imageMode ? (
            <div className="flex items-center gap-2">
              <span className="inline-flex items-center gap-2 rounded-full bg-accent-soft py-1 pl-1 pr-2 text-[13px] text-accent">
                {similarItem.data ? <Thumb item={similarItem.data.item} className="size-6" rounded="rounded-full" /> : <ImageUp className="ml-1 size-4" />}
                {similarId ? t("search.similarTo", { name: similarItem.data?.item.name ?? "…" }) : t("search.similarToImage")}
                <button onClick={() => navigate("/search")} aria-label={t("actions.close")} className="grid size-5 place-items-center rounded-full hover:bg-hover">
                  <X className="size-3" />
                </button>
              </span>
            </div>
          ) : (
            plan && (
              <PlanChips plan={plan} onDrop={onDrop} canRefine={rules.data?.canRefine && !refined.data} refining={thinking} onRefine={() => update("refine", "1")} />
            )
          )}
          {!similarId && !imageMode && q && (
            <div className="flex items-center gap-1">
              {(["all", "images", "documents", "videos", "other"] as Tab[]).map((key) => {
                const n = counts[key];
                if (key !== "all" && key !== tab && n === 0) return null;
                return (
                  <button
                    key={key}
                    onClick={() => setTab(key)}
                    className={cn(
                      "relative rounded-lg px-3 py-1.5 text-sm transition-colors",
                      tab === key ? "bg-elevated font-medium text-fg shadow-soft ring-1 ring-line" : "text-muted hover:bg-hover hover:text-fg",
                    )}
                  >
                    {t(`search.${key}`)}
                    {all.data && <span className="ml-1.5 text-xs text-subtle">{n >= 1500 ? "1.5k+" : formatNumber(n)}</span>}
                  </button>
                );
              })}
              <div className="flex-1" />
              {all.data && <span className="mr-1 hidden text-xs text-subtle md:inline">{t("search.resultsIn", { count: all.data.total, ms: all.data.tookMs })}</span>}
              <Select
                label="Sort"
                value={(sort || "relevance") as "relevance" | "newest" | "oldest" | "largest" | "name"}
                onChange={(v) => update("sort", v === "relevance" ? null : v)}
                options={(["relevance", "newest", "oldest", "largest", "name"] as const).map((v) => ({ value: v, label: t(`search.sort.${v}`) }))}
              />
            </div>
          )}
        </header>

        <main ref={listRef} className="thin-scroll min-h-0 flex-1 overflow-y-auto px-6 py-4" role="listbox" aria-label="Results">
          {notices.map((n) => (
            <Notice key={n} kind={n} />
          ))}
          {!q && !similarId && !imageMode ? (
            <EmptyState icon={<FileSearch />} title={t("search.placeholder")} hint={t("search.aiHint")} />
          ) : loading ? (
            <ResultsSkeleton />
          ) : results.length === 0 ? (
            <EmptyState icon={<FileSearch />} title={t("search.noResults", { q: q || "…" })} hint={t("search.noResultsHint")} />
          ) : tab === "images" || tab === "videos" || similarId || imageMode ? (
            <ImageGrid
              items={results.filter((r) => similarId || imageMode || isVisual(r))}
              onOpen={(i) => {
                const list = results.filter((r) => similarId || imageMode || isVisual(r));
                setLightbox({ items: list, index: i });
              }}
              targetHeight={220}
              footer={paged.hasNextPage && <LoadMore onVisible={() => void paged.fetchNextPage()} />}
            />
          ) : tab === "all" ? (
            <AllResults
              results={results}
              visualIntent={!!plan && (plan.isNatural || plan.kinds.includes("image"))}
              terms={terms}
              total={counts.images}
              selected={selected}
              onSelect={setSelected}
              onOpen={(item) => openItem(item, results)}
              onSeeImages={() => setTab("images")}
            />
          ) : (
            <div className="mx-auto max-w-4xl space-y-0.5">
              {results.map((r) => (
                <ResultRow key={r.id} item={r} terms={terms} selected={selected?.id === r.id} onSelect={() => setSelected(r)} onOpen={() => void api.open(r.id)} />
              ))}
              {paged.hasNextPage && <LoadMore onVisible={() => void paged.fetchNextPage()} />}
            </div>
          )}
        </main>
      </div>

      {showPane && wide && (
        <div className="w-[420px] shrink-0">
          <PreviewPane
            item={selected}
            query={q}
            onClose={() => setSelected(null)}
            onSimilar={(id) => navigate(`/search?similar=${id}`)}
            onOpenImage={() => openItem(selected, results)}
          />
        </div>
      )}
      {showPane && !wide && (
        <div className="fixed inset-y-0 right-0 z-30 w-[min(440px,92vw)] shadow-pop">
          <PreviewPane item={selected} query={q} onClose={() => setSelected(null)} onSimilar={(id) => navigate(`/search?similar=${id}`)} />
        </div>
      )}
      {lightbox && <Lightbox items={lightbox.items} index={lightbox.index} onIndex={(i) => setLightbox({ ...lightbox, index: i })} onClose={() => setLightbox(null)} />}
      {dragging && (
        <div className="pointer-events-none fixed inset-0 z-50 grid place-items-center bg-accent/10 backdrop-blur-[2px]">
          <div className="rounded-2xl border-2 border-dashed border-accent bg-elevated px-10 py-8 text-center shadow-pop">
            <Images className="mx-auto mb-2 size-8 text-accent" />
            <p className="font-medium">{t("search.dropImage")}</p>
          </div>
        </div>
      )}
    </div>
  );
}

function AllResults({
  results,
  visualIntent,
  terms,
  total,
  selected,
  onSelect,
  onOpen,
  onSeeImages,
}: {
  results: ResultItem[];
  visualIntent: boolean;
  terms: string[];
  total: number;
  selected: ResultItem | null;
  onSelect: (r: ResultItem) => void;
  onOpen: (r: ResultItem) => void;
  onSeeImages: () => void;
}) {
  const { t } = useTranslation();
  const images = results.filter(isVisual);
  const docs = results.filter((r) => !isVisual(r));
  const firstVisual = results.findIndex(isVisual);
  // Photos lead only when the request is about pictures (or nothing else matched).
  const imagesFirst = images.length > 0 && (docs.length === 0 || (visualIntent && firstVisual === 0));
  const imageSection = images.length > 0 && (
    <section key="images" className="mb-6">
      <SectionHeader icon={<Images className="size-4" />} title={t("search.images")}>
        {total > images.slice(0, 40).length && (
          <Button variant="ghost" size="sm" onClick={onSeeImages}>
            {t("search.seeAllImages", { count: total })}
          </Button>
        )}
      </SectionHeader>
      <ImageGrid items={images.slice(0, 40)} onOpen={(i) => onOpen(images[i]!)} targetHeight={imagesFirst ? 200 : 150} maxRows={imagesFirst ? 3 : 1} />
    </section>
  );
  const docSection = docs.length > 0 && (
    <section key="docs" className="mb-6">
      <SectionHeader icon={<FileSearch className="size-4" />} title={t("search.filesAndDocs")} />
      <div className="max-w-4xl space-y-0.5">
        {docs.map((r) => (
          <ResultRow key={r.id} item={r} terms={terms} selected={selected?.id === r.id} onSelect={() => onSelect(r)} onOpen={() => void api.open(r.id)} />
        ))}
      </div>
    </section>
  );
  return <div className="animate-fade-in">{imagesFirst ? [imageSection, docSection] : [docSection, imageSection]}</div>;
}

function SectionHeader({ icon, title, children }: { icon: React.ReactNode; title: string; children?: React.ReactNode }) {
  return (
    <div className="mb-2.5 flex items-center gap-2">
      <span className="text-muted">{icon}</span>
      <h2 className="text-sm font-semibold">{title}</h2>
      <div className="flex-1" />
      {children}
    </div>
  );
}

function Notice({ kind }: { kind: string }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const text = kind === "image-ai-missing" ? t("search.imageAiMissing") : kind === "images-indexing" ? t("search.imagesIndexing") : null;
  if (!text) return null;
  return (
    <div className="mb-4 flex items-center gap-3 rounded-xl border border-accent/20 bg-accent-soft/60 px-4 py-2.5 text-sm">
      {kind === "image-ai-missing" ? <Sparkles className="size-4 shrink-0 text-accent" /> : <Info className="size-4 shrink-0 text-accent" />}
      <span className="flex-1">{text}</span>
      {kind === "image-ai-missing" && (
        <Button size="sm" variant="ai" onClick={() => navigate("/settings#ai")}>
          {t("search.enable")}
        </Button>
      )}
    </div>
  );
}

function LoadMore({ onVisible }: { onVisible: () => void }) {
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!ref.current) return;
    const io = new IntersectionObserver(([e]) => e?.isIntersecting && onVisible(), { rootMargin: "600px" });
    io.observe(ref.current);
    return () => io.disconnect();
  }, [onVisible]);
  return <div ref={ref} className="h-10" />;
}

function ResultsSkeleton() {
  return (
    <div className="space-y-6">
      <div className="flex gap-1.5">
        {[220, 160, 260, 190, 230].map((w, i) => (
          <Skeleton key={i} className="h-[170px]" style={{ width: w } as React.CSSProperties} />
        ))}
      </div>
      <div className="max-w-4xl space-y-4">
        {[0, 1, 2, 3, 4].map((i) => (
          <div key={i} className="flex gap-3">
            <Skeleton className="size-10 shrink-0 rounded-xl" />
            <div className="flex-1 space-y-2">
              <Skeleton className="h-4 w-1/3" />
              <Skeleton className="h-3 w-1/2" />
              <Skeleton className="h-3 w-5/6" />
            </div>
          </div>
        ))}
      </div>
    </div>
  );
}
