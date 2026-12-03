import { useState } from "react";
import { useTranslation } from "react-i18next";
import { Copy, ExternalLink, FileText, FolderOpen, Images, ScanText, Star, X } from "lucide-react";
import { api, fileUrl } from "@/api/client";
import type { ResultItem } from "@/api/types";
import { useItem, useItemText } from "@/api/hooks";
import { browserAudio, browserVideo, cn, formatBytes, formatDate, itemDate, kindLabel } from "@/lib/utils";
import { useQueryClient } from "@tanstack/react-query";
import { Button, IconButton, Segmented, Skeleton } from "./ui";
import { FileIcon } from "./FileIcon";
import { Highlighted, ReasonBadges, Thumb, useItemActions } from "./results";

/** Right-hand details/preview panel for the selected (non-photo) result. */
export function PreviewPane({ item, query, onClose, onOpenImage, onSimilar }: { item: ResultItem; query: string; onClose: () => void; onOpenImage?: () => void; onSimilar: (id: number) => void }) {
  const { t } = useTranslation();
  const actions = useItemActions();
  const qc = useQueryClient();
  const { data } = useItem(item.id);
  const isPdf = item.ext === "pdf";
  const [mode, setMode] = useState<"preview" | "text">(isPdf ? "preview" : "text");
  const hasText = ["document", "spreadsheet", "presentation", "code"].includes(item.kind) || !!data?.ocrText;
  const text = useItemText(item.id, query, hasText && (mode === "text" || !isPdf));

  return (
    <aside className="flex h-full flex-col overflow-hidden border-l border-line bg-elevated animate-fade-in">
      <div className="flex items-start gap-3 border-b border-line p-4">
        {item.hasThumb ? <Thumb item={item} className="size-12 shrink-0 border border-line" /> : <FileIcon kind={item.kind} ext={item.ext} />}
        <div className="min-w-0 flex-1">
          <h2 className="break-words text-[15px] font-semibold leading-snug">{data?.title && data.title !== item.name ? data.title : item.name}</h2>
          <p className="mt-0.5 truncate text-xs text-muted" title={data?.path}>
            {data?.title && data.title !== item.name ? item.name : item.folder}
          </p>
        </div>
        <IconButton label={t("actions.close")} size="iconSm" onClick={onClose}>
          <X />
        </IconButton>
      </div>
      <div className="flex flex-wrap gap-2 border-b border-line px-4 py-3">
        <Button variant="primary" size="sm" onClick={() => actions.open(item.id)}>
          <ExternalLink /> {t("actions.open")}
        </Button>
        <Button size="sm" onClick={() => actions.reveal(item.id)}>
          <FolderOpen /> {t("actions.reveal")}
        </Button>
        <IconButton label={t("actions.copyPath")} size="iconSm" onClick={() => void actions.copyPath(item.id)}>
          <Copy />
        </IconButton>
        <IconButton label={t("actions.similar")} size="iconSm" onClick={() => onSimilar(item.id)}>
          <Images />
        </IconButton>
        {data && (
          <IconButton
            label={t("actions.favorite")}
            size="iconSm"
            onClick={async () => {
              await api.favorite(item.id, !data.favorite);
              await qc.invalidateQueries({ queryKey: ["item", item.id] });
            }}
          >
            <Star className={cn(data.favorite && "fill-amber-400 text-amber-400")} />
          </IconButton>
        )}
      </div>
      <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1.5 border-b border-line px-4 py-3 text-[13px]">
        <dt className="text-muted">Type</dt>
        <dd>
          {kindLabel[item.kind]}
          {item.ext ? ` · .${item.ext}` : ""}
        </dd>
        <dt className="text-muted">Modified</dt>
        <dd>{formatDate(itemDate(item), true)}</dd>
        {item.kind !== "folder" && (
          <>
            <dt className="text-muted">Size</dt>
            <dd>{formatBytes(item.size)}</dd>
          </>
        )}
        {data?.author && (
          <>
            <dt className="text-muted">Author</dt>
            <dd className="truncate">{data.author}</dd>
          </>
        )}
        {data?.pages != null && (
          <>
            <dt className="text-muted">{item.kind === "presentation" ? "Slides" : item.kind === "spreadsheet" ? "Sheets" : "Pages"}</dt>
            <dd>{data.pages}</dd>
          </>
        )}
        <dt className="text-muted">Folder</dt>
        <dd className="break-all text-muted">{item.folder}</dd>
        {data && data.copies > 1 && (
          <>
            <dt className="text-muted">Copies</dt>
            <dd>{data.copies}</dd>
          </>
        )}
      </dl>
      {item.reasons.length > 0 && (
        <div className="border-b border-line px-4 py-2.5">
          <ReasonBadges reasons={item.reasons} />
        </div>
      )}
      <div className="flex min-h-0 flex-1 flex-col">
        {isPdf && (
          <div className="flex items-center gap-2 px-4 pt-3">
            <Segmented
              value={mode}
              onChange={setMode}
              options={[
                { value: "preview", label: "Preview" },
                { value: "text", label: "Text" },
              ]}
            />
          </div>
        )}
        <div className="thin-scroll min-h-0 flex-1 overflow-y-auto p-4">
          {item.kind === "image" ? (
            <button onClick={onOpenImage} className="block w-full">
              <Thumb item={item} className="w-full" fit="contain" style={{ aspectRatio: item.width && item.height ? `${item.width}/${item.height}` : "4/3" }} />
            </button>
          ) : browserVideo.has(item.ext) ? (
            <video src={fileUrl(item.id)} controls className="w-full rounded-lg bg-black" />
          ) : browserAudio.has(item.ext) ? (
            <audio src={fileUrl(item.id)} controls className="w-full" />
          ) : isPdf && mode === "preview" ? (
            <iframe
              title={item.name}
              src={`${fileUrl(item.id)}#page=${item.snippet?.page ?? 1}&view=FitH`}
              className="h-full min-h-[480px] w-full rounded-lg border border-line bg-white"
            />
          ) : hasText ? (
            text.isLoading ? (
              <div className="space-y-2">
                <Skeleton className="h-4 w-11/12" />
                <Skeleton className="h-4 w-10/12" />
                <Skeleton className="h-4 w-9/12" />
              </div>
            ) : text.data && text.data.blocks.length > 0 ? (
              <TextBlocks blocks={text.data.blocks} />
            ) : (
              <p className="text-sm text-muted">No text could be extracted from this file.</p>
            )
          ) : (
            <div className="grid place-items-center py-10 text-muted">
              <FileText className="size-10 opacity-40" />
            </div>
          )}
        </div>
      </div>
    </aside>
  );
}

function TextBlocks({ blocks }: { blocks: { source: string; page?: number; text: string; highlights: { start: number; length: number }[] }[] }) {
  let lastPage: number | undefined;
  return (
    <div className="space-y-3 text-[13px] leading-relaxed">
      {blocks.map((b, i) => {
        const showPage = b.page != null && b.page !== lastPage;
        lastPage = b.page;
        return (
          <div key={i}>
            {showPage && <div className="mb-1 text-[11px] font-semibold uppercase tracking-wide text-subtle">Page {b.page}</div>}
            {b.source === "ocr" && (
              <div className="mb-1 flex items-center gap-1 text-[11px] font-semibold uppercase tracking-wide text-accent">
                <ScanText className="size-3" /> Recognized text
              </div>
            )}
            <p className="whitespace-pre-wrap text-fg/90">
              <Highlighted text={b.text} spans={b.highlights} />
            </p>
          </div>
        );
      })}
    </div>
  );
}
