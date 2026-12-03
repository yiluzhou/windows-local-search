import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { useInfiniteQuery, useQuery } from "@tanstack/react-query";
import { useVirtualizer } from "@tanstack/react-virtual";
import { Images } from "lucide-react";
import { api } from "@/api/client";
import type { ResultItem } from "@/api/types";
import { useElementWidth } from "@/api/hooks";
import { justify, type Row } from "@/lib/justify";
import { Thumb } from "@/components/results";
import { Lightbox } from "@/components/Lightbox";
import { EmptyState, Skeleton } from "@/components/ui";
import { cn, formatNumber, itemDate } from "@/lib/utils";

const PAGE = 400;
const GAP = 4;
type Entry = { type: "header"; key: string; label: string; count: number; height: number } | { type: "row"; key: string; row: Row<ResultItem & { aspect: number }>; height: number };

/** Timeline of every photo, newest first, grouped by month. Virtualized for tens of thousands of images. */
export function PhotosPage() {
  const { t, i18n } = useTranslation();
  const scrollRef = useRef<HTMLDivElement>(null);
  const width = useElementWidth(scrollRef);
  const [lightbox, setLightbox] = useState<number | null>(null);
  const [zoom, setZoom] = useState(180);

  const pages = useInfiniteQuery({
    queryKey: ["photos"],
    queryFn: ({ pageParam, signal }) => api.photos(pageParam, PAGE, signal),
    initialPageParam: 0,
    getNextPageParam: (last, all) => (all.length * PAGE < last.total ? all.length * PAGE : undefined),
    staleTime: 60_000,
  });
  const months = useQuery({ queryKey: ["photo-months"], queryFn: api.photoMonths, staleTime: 60_000 });
  const items = useMemo(() => pages.data?.pages.flatMap((p) => p.items) ?? [], [pages.data]);
  const total = pages.data?.pages[0]?.total ?? 0;

  const monthFmt = useMemo(() => new Intl.DateTimeFormat(i18n.language, { year: "numeric", month: "long" }), [i18n.language]);
  const entries = useMemo<Entry[]>(() => {
    const out: Entry[] = [];
    if (width <= 0) return out;
    const groups = new Map<string, ResultItem[]>();
    for (const it of items) {
      const d = new Date(itemDate(it));
      const key = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}`;
      const g = groups.get(key);
      if (g) g.push(it);
      else groups.set(key, [it]);
    }
    for (const [key, list] of groups) {
      const [y, m] = key.split("-").map(Number);
      out.push({ type: "header", key, label: monthFmt.format(new Date(y!, m! - 1, 1)), count: list.length, height: 52 });
      const rows = justify(
        list.map((it) => ({ ...it, aspect: it.width && it.height ? it.width / it.height : 1.5 })),
        width - 48,
        zoom,
        GAP,
      );
      rows.forEach((row, i) => out.push({ type: "row", key: `${key}-${i}`, row, height: row.height + GAP }));
    }
    return out;
  }, [items, width, zoom, monthFmt]);

  const virtualizer = useVirtualizer({
    count: entries.length,
    getScrollElement: () => scrollRef.current,
    estimateSize: (i) => entries[i]?.height ?? 200,
    overscan: 6,
  });
  useEffect(() => virtualizer.measure(), [entries, virtualizer]);

  const virtualItems = virtualizer.getVirtualItems();
  const last = virtualItems[virtualItems.length - 1];
  useEffect(() => {
    if (last && last.index > entries.length - 15 && pages.hasNextPage && !pages.isFetchingNextPage) void pages.fetchNextPage();
  }, [last, entries.length, pages]);

  const indexById = useMemo(() => new Map(items.map((it, i) => [it.id, i])), [items]);
  const years = useMemo(() => [...new Set((months.data ?? []).map((m) => m.month.slice(0, 4)).filter((y) => /^\d{4}$/.test(y)))], [months.data]);

  const jumpToYear = async (year: string) => {
    if (!entries.some((e) => e.type === "header" && e.key.startsWith(year)) && pages.hasNextPage) {
      await pages.fetchNextPage();
      return; // entries recompute on next render; clicking again continues
    }
    const idx = entries.findIndex((e) => e.type === "header" && e.key.startsWith(year));
    if (idx >= 0) virtualizer.scrollToIndex(idx, { align: "start" });
  };

  return (
    <div className="flex h-full flex-col">
      <header className="flex shrink-0 items-end justify-between gap-4 border-b border-line px-8 pb-4 pt-6">
        <div>
          <h1 className="font-[family-name:var(--font-display)] text-2xl font-semibold">{t("photos.title")}</h1>
          <p className="mt-0.5 text-sm text-muted">{t("photos.subtitle", { count: formatNumber(total) as unknown as number })}</p>
        </div>
        <label className="flex items-center gap-2 text-xs text-muted">
          <Images className="size-4" />
          <input type="range" min={110} max={320} value={zoom} onChange={(e) => setZoom(Number(e.target.value))} className="w-28 accent-[var(--accent)]" aria-label="Thumbnail size" />
        </label>
      </header>
      <div className="relative flex min-h-0 flex-1">
        <div ref={scrollRef} className="thin-scroll min-h-0 flex-1 overflow-y-auto px-6">
          {pages.isLoading ? (
            <div className="grid grid-cols-6 gap-1 pt-6">
              {Array.from({ length: 24 }, (_, i) => (
                <Skeleton key={i} className="aspect-[4/3]" />
              ))}
            </div>
          ) : items.length === 0 ? (
            <EmptyState icon={<Images />} title={t("photos.empty")} />
          ) : (
            <div style={{ height: virtualizer.getTotalSize(), position: "relative" }}>
              {virtualItems.map((v) => {
                const e = entries[v.index]!;
                return (
                  <div key={e.key} style={{ position: "absolute", top: 0, left: 0, right: 0, transform: `translateY(${v.start}px)`, height: e.height }}>
                    {e.type === "header" ? (
                      <div className="flex items-baseline gap-2 pb-2 pt-5">
                        <h2 className="text-[15px] font-semibold">{e.label}</h2>
                        <span className="text-xs text-subtle">{e.count}</span>
                      </div>
                    ) : (
                      <div className="flex" style={{ gap: GAP }}>
                        {e.row.items.map(({ item, width: w }) => (
                          <button
                            key={item.id}
                            onClick={() => setLightbox(indexById.get(item.id) ?? 0)}
                            className="group relative shrink-0 overflow-hidden rounded-md"
                            style={{ width: w, height: e.row.height }}
                            title={item.name}
                          >
                            <Thumb item={item} className="size-full transition-transform duration-300 group-hover:scale-[1.03]" rounded="rounded-md" />
                          </button>
                        ))}
                      </div>
                    )}
                  </div>
                );
              })}
            </div>
          )}
        </div>
        {years.length > 1 && (
          <nav className="flex w-14 shrink-0 flex-col items-center gap-0.5 overflow-y-auto py-4 text-[11px]" aria-label="Years">
            {years.map((y) => (
              <button key={y} onClick={() => void jumpToYear(y)} className={cn("rounded-md px-2 py-1 text-muted hover:bg-hover hover:text-fg")}>
                {y}
              </button>
            ))}
          </nav>
        )}
      </div>
      {lightbox != null && <Lightbox items={items} index={lightbox} onIndex={setLightbox} onClose={() => setLightbox(null)} />}
    </div>
  );
}
