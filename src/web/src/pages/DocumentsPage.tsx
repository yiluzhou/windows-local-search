import { useMemo, useRef, useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router";
import { FileText } from "lucide-react";
import { api } from "@/api/client";
import type { ResultItem } from "@/api/types";
import { useMediaQuery, useSearchPages } from "@/api/hooks";
import { ResultRow } from "@/components/results";
import { PreviewPane } from "@/components/PreviewPane";
import { EmptyState, Segmented, Select, Skeleton } from "@/components/ui";

const FILTERS = {
  all: { kind: "document,spreadsheet,presentation" },
  pdf: { ext: "pdf" },
  word: { ext: "docx,doc,odt,rtf" },
  slides: { kind: "presentation" },
  sheets: { kind: "spreadsheet" },
  text: { ext: "txt,md,markdown,log,htm,html" },
} as const;
type FilterKey = keyof typeof FILTERS;

/** Browse documents by type, newest first, with the same preview pane as search. */
export function DocumentsPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [filter, setFilter] = useState<FilterKey>("all");
  const [sort, setSort] = useState<"newest" | "oldest" | "largest" | "name">("newest");
  const [selected, setSelected] = useState<ResultItem | null>(null);
  const wide = useMediaQuery("(min-width: 1180px)");
  const params = useMemo(() => ({ q: "", ...FILTERS[filter], sort }), [filter, sort]);
  const pages = useSearchPages(params, 80);
  const items = useMemo(() => pages.data?.pages.flatMap((p) => p.results) ?? [], [pages.data]);
  const sentinel = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!sentinel.current) return;
    const io = new IntersectionObserver(([e]) => e?.isIntersecting && pages.hasNextPage && void pages.fetchNextPage(), { rootMargin: "600px" });
    io.observe(sentinel.current);
    return () => io.disconnect();
  }, [pages]);

  return (
    <div className="flex h-full min-h-0">
      <div className="flex min-w-0 flex-1 flex-col">
        <header className="shrink-0 space-y-4 border-b border-line px-8 pb-4 pt-6">
          <div>
            <h1 className="font-[family-name:var(--font-display)] text-2xl font-semibold">{t("documents.title")}</h1>
            <p className="mt-0.5 text-sm text-muted">{t("documents.subtitle")}</p>
          </div>
          <div className="flex items-center gap-3">
            <Segmented
              value={filter}
              onChange={(v) => {
                setFilter(v);
                setSelected(null);
              }}
              options={[
                { value: "all", label: t("search.all") },
                { value: "pdf", label: "PDF" },
                { value: "word", label: "Word" },
                { value: "slides", label: "Slides" },
                { value: "sheets", label: "Sheets" },
                { value: "text", label: "Text" },
              ]}
            />
            <div className="flex-1" />
            {pages.data && <span className="text-xs text-subtle">{t("common.items", { count: pages.data.pages[0]?.total ?? 0 })}</span>}
            <Select
              label="Sort"
              value={sort}
              onChange={setSort}
              options={(["newest", "oldest", "largest", "name"] as const).map((v) => ({ value: v, label: t(`search.sort.${v}`) }))}
            />
          </div>
        </header>
        <main className="thin-scroll min-h-0 flex-1 overflow-y-auto px-6 py-3">
          {pages.isLoading ? (
            <div className="max-w-4xl space-y-4 pt-2">
              {[0, 1, 2, 3, 4, 5].map((i) => (
                <Skeleton key={i} className="h-14" />
              ))}
            </div>
          ) : items.length === 0 ? (
            <EmptyState icon={<FileText />} title="No documents yet" />
          ) : (
            <div className="max-w-4xl space-y-0.5">
              {items.map((r) => (
                <ResultRow key={r.id} item={r} terms={[]} selected={selected?.id === r.id} onSelect={() => setSelected(r)} onOpen={() => void api.open(r.id)} />
              ))}
              <div ref={sentinel} className="h-8" />
            </div>
          )}
        </main>
      </div>
      {selected && (
        <div className={wide ? "w-[420px] shrink-0" : "fixed inset-y-0 right-0 z-30 w-[min(440px,92vw)] shadow-pop"}>
          <PreviewPane item={selected} query="" onClose={() => setSelected(null)} onSimilar={(id) => navigate(`/search?similar=${id}`)} />
        </div>
      )}
    </div>
  );
}
