import { memo, useMemo, useRef, useState, type CSSProperties, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { toast } from "sonner";
import { Copy, ExternalLink, FolderOpen, Images, Play, ScanText, Sparkles, Type, Wand2 } from "lucide-react";
import { api, thumbUrl } from "@/api/client";
import type { Reason, ResultItem, Snippet } from "@/api/types";
import { useElementWidth } from "@/api/hooks";
import { justify } from "@/lib/justify";
import { cn, formatBytes, formatDate, highlightParts, itemDate, shortFolder } from "@/lib/utils";
import { FileIcon } from "./FileIcon";
import { IconButton } from "./ui";

export function useItemActions() {
  const { t } = useTranslation();
  return {
    open: (id: number) => api.open(id).catch(() => toast.error(t("common.error"))),
    reveal: (id: number) => api.reveal(id).catch(() => toast.error(t("common.error"))),
    copyPath: async (id: number) => {
      const { path } = await api.itemPath(id);
      await navigator.clipboard.writeText(path);
      toast.success(t("actions.copied"), { description: path });
    },
  };
}

export function Thumb({ item, className, fit = "cover", rounded = "rounded-lg", style }: { item: ResultItem; className?: string; fit?: "cover" | "contain"; rounded?: string; style?: CSSProperties }) {
  const [loaded, setLoaded] = useState(false);
  const [failed, setFailed] = useState(false);
  if (!item.hasThumb || failed) {
    return (
      <div className={cn("grid place-items-center bg-sunken", rounded, className)} style={style}>
        <FileIcon kind={item.kind} ext={item.ext} size="lg" />
      </div>
    );
  }
  return (
    <div className={cn("relative overflow-hidden bg-sunken", rounded, !loaded && "skeleton", className)} style={style}>
      <img
        src={thumbUrl(item.id)}
        alt={item.name}
        loading="lazy"
        decoding="async"
        draggable={false}
        onLoad={() => setLoaded(true)}
        onError={() => setFailed(true)}
        className={cn("size-full transition-opacity duration-300", fit === "cover" ? "object-cover" : "object-contain", loaded ? "opacity-100" : "opacity-0")}
      />
      {item.kind === "video" && (
        <span className="absolute bottom-1.5 left-1.5 grid size-6 place-items-center rounded-full bg-black/55 text-white">
          <Play className="size-3 fill-current" />
        </span>
      )}
    </div>
  );
}

export function Highlighted({ text, spans, className }: { text: string; spans: { start: number; length: number }[]; className?: string }) {
  return (
    <span className={className}>
      {highlightParts(text, spans).map((p, i) => (p.hit ? <mark key={i}>{p.text}</mark> : <span key={i}>{p.text}</span>))}
    </span>
  );
}

/** Highlights query terms inside a file name (client-side, case-insensitive). */
export function NameHighlight({ name, terms }: { name: string; terms: string[] }) {
  const spans = useMemo(() => {
    const lower = name.toLowerCase();
    const out: { start: number; length: number }[] = [];
    for (const t of terms) {
      if (t.length < 2) continue;
      let i = lower.indexOf(t.toLowerCase());
      while (i >= 0) {
        out.push({ start: i, length: t.length });
        i = lower.indexOf(t.toLowerCase(), i + t.length);
      }
    }
    return out;
  }, [name, terms]);
  return <Highlighted text={name} spans={spans} />;
}

const reasonIcon: Record<Reason["type"], typeof Sparkles> = {
  name: Type,
  content: Type,
  ocr: ScanText,
  caption: Wand2,
  visual: Sparkles,
  meaning: Sparkles,
  similar: Images,
};

export function ReasonBadges({ reasons, compact }: { reasons: Reason[]; compact?: boolean }) {
  const { t } = useTranslation();
  if (reasons.length === 0) return null;
  return (
    <div className="flex flex-wrap items-center gap-1">
      {reasons.map((r) => {
        const Icon = reasonIcon[r.type] ?? Sparkles;
        const ai = r.type === "visual" || r.type === "meaning" || r.type === "caption" || r.type === "similar";
        return (
          <span
            key={r.type}
            className={cn(
              "inline-flex items-center gap-1 rounded-md px-1.5 py-0.5 text-[11px] font-medium",
              ai ? "bg-accent-soft text-accent" : "bg-sunken text-muted",
            )}
          >
            <Icon className="size-3" />
            {!compact && t(`reasons.${r.type}`)}
          </span>
        );
      })}
    </div>
  );
}

function SnippetText({ snippet }: { snippet: Snippet }) {
  return (
    <p className="mt-1 line-clamp-2 text-[13px] leading-relaxed text-muted">
      <Highlighted text={snippet.text} spans={snippet.highlights} />
    </p>
  );
}

export const ResultRow = memo(function ResultRow({
  item,
  terms,
  selected,
  onSelect,
  onOpen,
}: {
  item: ResultItem;
  terms: string[];
  selected?: boolean;
  onSelect: () => void;
  onOpen: () => void;
}) {
  const { t } = useTranslation();
  const actions = useItemActions();
  return (
    <div
      role="option"
      aria-selected={selected}
      tabIndex={-1}
      data-id={item.id}
      onClick={onSelect}
      onDoubleClick={onOpen}
      className={cn(
        "group relative flex cursor-default items-start gap-3.5 rounded-xl px-3 py-3 transition-colors",
        selected ? "bg-accent-soft/70 ring-1 ring-accent/25" : "hover:bg-hover",
      )}
    >
      {item.hasThumb && (item.kind === "image" || item.kind === "video" || item.kind === "presentation" || item.ext === "pdf") ? (
        <Thumb item={item} className="size-14 shrink-0 border border-line" />
      ) : (
        <FileIcon kind={item.kind} ext={item.ext} className="mt-0.5" />
      )}
      <div className="min-w-0 flex-1">
        <div className="flex items-baseline gap-2">
          <span className="truncate text-[15px] font-medium">
            <NameHighlight name={item.name} terms={terms} />
          </span>
          {item.snippet?.page != null && <span className="shrink-0 text-xs text-subtle">p.{item.snippet.page}</span>}
        </div>
        <div className="mt-0.5 flex min-w-0 items-center gap-1.5 text-xs text-subtle">
          <span className="truncate" title={item.folder}>
            {shortFolder(item.folder)}
          </span>
          <span>·</span>
          <span className="shrink-0">{formatDate(itemDate(item))}</span>
          {item.kind !== "folder" && (
            <>
              <span>·</span>
              <span className="shrink-0">{formatBytes(item.size)}</span>
            </>
          )}
        </div>
        {item.snippet && <SnippetText snippet={item.snippet} />}
        <div className="mt-1.5">
          <ReasonBadges reasons={item.reasons} />
        </div>
      </div>
      <div className="absolute right-2 top-2 hidden items-center gap-0.5 rounded-lg bg-elevated/95 p-0.5 shadow-soft group-hover:flex">
        <IconButton label={t("actions.open")} size="iconSm" onClick={(e) => (e.stopPropagation(), actions.open(item.id))}>
          <ExternalLink />
        </IconButton>
        <IconButton label={t("actions.reveal")} size="iconSm" onClick={(e) => (e.stopPropagation(), actions.reveal(item.id))}>
          <FolderOpen />
        </IconButton>
        <IconButton label={t("actions.copyPath")} size="iconSm" onClick={(e) => (e.stopPropagation(), void actions.copyPath(item.id))}>
          <Copy />
        </IconButton>
      </div>
    </div>
  );
});

/** Justified photo grid. Rows use content-visibility so thousands of images stay smooth. */
export function ImageGrid({
  items,
  onOpen,
  selectedId,
  targetHeight = 200,
  maxRows,
  gap = 6,
  footer,
}: {
  items: ResultItem[];
  onOpen: (index: number) => void;
  selectedId?: number | null;
  targetHeight?: number;
  maxRows?: number;
  gap?: number;
  footer?: ReactNode;
}) {
  const ref = useRef<HTMLDivElement>(null);
  const width = useElementWidth(ref);
  const indexById = useMemo(() => new Map(items.map((it, i) => [it.id, i])), [items]);
  const rows = useMemo(
    () =>
      justify(
        items.map((it) => ({ ...it, aspect: it.width && it.height ? it.width / it.height : 1.5 })),
        width,
        targetHeight,
        gap,
        maxRows,
      ),
    [items, width, targetHeight, gap, maxRows],
  );
  return (
    <div ref={ref} className="w-full">
      {rows.map((row, r) => (
        <div key={r} className="flex" style={{ gap, marginBottom: gap, height: row.height, contentVisibility: "auto", containIntrinsicSize: `auto ${row.height}px` }}>
          {row.items.map(({ item, width: w }) => (
            <PhotoTile
              key={item.id}
              item={item}
              width={w}
              height={row.height}
              selected={selectedId === item.id}
              onClick={() => onOpen(indexById.get(item.id) ?? 0)}
            />
          ))}
        </div>
      ))}
      {footer}
    </div>
  );
}

const PhotoTile = memo(function PhotoTile({
  item,
  width,
  height,
  selected,
  onClick,
}: {
  item: ResultItem;
  width: number;
  height: number;
  selected?: boolean;
  onClick: () => void;
}) {
  const visual = item.reasons.find((r) => r.type === "visual" || r.type === "similar");
  return (
    <button
      data-id={item.id}
      onClick={onClick}
      title={item.name}
      className={cn(
        "group relative shrink-0 overflow-hidden rounded-lg outline-offset-2 transition-transform focus-visible:outline-2",
        selected && "ring-2 ring-accent ring-offset-2 ring-offset-bg",
      )}
      style={{ width, height }}
    >
      <Thumb item={item} className="size-full transition-transform duration-300 group-hover:scale-[1.03]" rounded="rounded-lg" />
      <div className="pointer-events-none absolute inset-x-0 bottom-0 flex items-end justify-between gap-2 bg-gradient-to-t from-black/60 to-transparent p-2 opacity-0 transition-opacity group-hover:opacity-100">
        <span className="truncate text-left text-xs font-medium text-white">{item.name}</span>
        {visual?.score != null && visual.type === "visual" && (
          <span className="shrink-0 rounded bg-white/20 px-1 text-[10px] text-white backdrop-blur">
            <Sparkles className="mr-0.5 inline size-2.5" />
          </span>
        )}
      </div>
    </button>
  );
});
