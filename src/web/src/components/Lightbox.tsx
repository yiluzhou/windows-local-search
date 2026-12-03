import { useCallback, useEffect, useState } from "react";
import { Dialog } from "radix-ui";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router";
import { Camera, ChevronLeft, ChevronRight, Copy, ExternalLink, FolderOpen, Images, Info, MapPin, ScanText, Wand2, X } from "lucide-react";
import { fileUrl, previewUrl, thumbUrl } from "@/api/client";
import type { ResultItem } from "@/api/types";
import { useItem, useSimilar } from "@/api/hooks";
import { browserImage, cn, formatBytes, formatDate, itemDate } from "@/lib/utils";
import { Button, IconButton } from "./ui";
import { useItemActions, Thumb } from "./results";

/** Full-screen photo/video viewer with metadata, recognized text and similar photos. */
export function Lightbox({ items, index, onIndex, onClose }: { items: ResultItem[]; index: number; onIndex: (i: number) => void; onClose: () => void }) {
  const { t } = useTranslation();
  const item = items[index];
  const [info, setInfo] = useState(() => localStorage.getItem("ls-lightbox-info") !== "0");
  const actions = useItemActions();
  const navigate = useNavigate();

  const go = useCallback((d: number) => onIndex(Math.max(0, Math.min(items.length - 1, index + d))), [index, items.length, onIndex]);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
      else if (e.key === "ArrowRight") go(1);
      else if (e.key === "ArrowLeft") go(-1);
      else if (e.key.toLowerCase() === "i") setInfo((v) => !v);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [go, onClose]);
  useEffect(() => localStorage.setItem("ls-lightbox-info", info ? "1" : "0"), [info]);
  // Preload neighbours for instant arrows.
  useEffect(() => {
    for (const n of [items[index + 1], items[index - 1]]) {
      if (n && n.kind === "image") {
        const img = new Image();
        img.src = browserImage.has(n.ext) && n.size < 25_000_000 ? fileUrl(n.id) : previewUrl(n.id);
      }
    }
  }, [index, items]);

  if (!item) return null;
  const isVideo = item.kind === "video";
  const src = isVideo ? fileUrl(item.id) : browserImage.has(item.ext) && item.size < 25_000_000 ? fileUrl(item.id) : previewUrl(item.id);

  return (
    <Dialog.Root open onOpenChange={(o) => !o && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="fixed inset-0 z-40 bg-black/90 backdrop-blur-sm animate-fade-in" />
        <Dialog.Content className="fixed inset-0 z-50 flex outline-none" aria-describedby={undefined}>
          <Dialog.Title className="sr-only">{item.name}</Dialog.Title>
          <div className="relative flex min-w-0 flex-1 flex-col">
            <div className="flex h-14 shrink-0 items-center gap-2 px-4 text-white">
              <div className="min-w-0 flex-1">
                <div className="truncate text-sm font-medium">{item.name}</div>
                <div className="text-xs text-white/60">
                  {index + 1} / {items.length} · {formatDate(itemDate(item), true)}
                </div>
              </div>
              <LightboxButton label={t("actions.similar")} onClick={() => (onClose(), navigate(`/search?similar=${item.id}`))}>
                <Images />
              </LightboxButton>
              <LightboxButton label={t("actions.open")} onClick={() => actions.open(item.id)}>
                <ExternalLink />
              </LightboxButton>
              <LightboxButton label={t("actions.reveal")} onClick={() => actions.reveal(item.id)}>
                <FolderOpen />
              </LightboxButton>
              <LightboxButton label={t("actions.copyPath")} onClick={() => void actions.copyPath(item.id)}>
                <Copy />
              </LightboxButton>
              <LightboxButton label={t("actions.details")} onClick={() => setInfo((v) => !v)} active={info}>
                <Info />
              </LightboxButton>
              <Dialog.Close asChild>
                <LightboxButton label={t("actions.close")}>
                  <X />
                </LightboxButton>
              </Dialog.Close>
            </div>
            <div className="relative flex min-h-0 flex-1 items-center justify-center px-16 pb-6">
              {isVideo ? (
                <video key={item.id} src={src} controls autoPlay className="max-h-full max-w-full rounded-lg" />
              ) : (
                <img key={item.id} src={src} alt={item.name} className="max-h-full max-w-full rounded-md object-contain shadow-pop animate-fade-in" />
              )}
              {index > 0 && (
                <button onClick={() => go(-1)} aria-label={t("actions.previous")} className="absolute left-3 top-1/2 grid size-11 -translate-y-1/2 place-items-center rounded-full bg-white/10 text-white hover:bg-white/20">
                  <ChevronLeft />
                </button>
              )}
              {index < items.length - 1 && (
                <button onClick={() => go(1)} aria-label={t("actions.next")} className="absolute right-3 top-1/2 grid size-11 -translate-y-1/2 place-items-center rounded-full bg-white/10 text-white hover:bg-white/20">
                  <ChevronRight />
                </button>
              )}
            </div>
          </div>
          {info && <InfoPanel item={item} onSimilar={(id) => (onClose(), navigate(`/search?similar=${id}`))} />}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

function LightboxButton({ label, children, onClick, active }: { label: string; children: React.ReactNode; onClick?: () => void; active?: boolean }) {
  return (
    <IconButton label={label} onClick={onClick} className={cn("text-white/85 hover:bg-white/15 hover:text-white", active && "bg-white/15")}>
      {children}
    </IconButton>
  );
}

function InfoPanel({ item, onSimilar }: { item: ResultItem; onSimilar: (id: number) => void }) {
  const { t } = useTranslation();
  const { data } = useItem(item.id);
  const similar = useSimilar(item.kind === "image" ? item.id : null);
  return (
    <aside className="thin-scroll w-80 shrink-0 overflow-y-auto border-l border-white/10 bg-[#121317] p-5 text-sm text-white/85 animate-fade-in">
      <h3 className="mb-3 text-xs font-semibold uppercase tracking-wide text-white/50">{t("actions.details")}</h3>
      <dl className="space-y-2.5">
        <Row label="Date">{formatDate(itemDate(item), true)}</Row>
        {item.width && item.height && (
          <Row label="Size">
            {item.width} × {item.height} · {formatBytes(item.size)}
          </Row>
        )}
        {data?.camera && (
          <Row label={<Camera className="size-3.5" />}>
            {data.camera}
            {data.lens ? ` · ${data.lens}` : ""}
          </Row>
        )}
        {data?.latitude != null && data.longitude != null && (
          <Row label={<MapPin className="size-3.5" />}>
            {data.latitude.toFixed(4)}, {data.longitude.toFixed(4)}
          </Row>
        )}
        <Row label="Folder">
          <span className="break-all text-white/70">{item.folder}</span>
        </Row>
        {data && data.copies > 1 && <Row label="Copies">{data.copies}</Row>}
      </dl>
      {data?.caption && (
        <section className="mt-5">
          <h4 className="mb-1.5 flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wide text-white/50">
            <Wand2 className="size-3.5" /> {t("reasons.caption")}
          </h4>
          <p className="leading-relaxed">{data.caption}</p>
        </section>
      )}
      {data?.ocrText && (
        <section className="mt-5">
          <h4 className="mb-1.5 flex items-center gap-1.5 text-xs font-semibold uppercase tracking-wide text-white/50">
            <ScanText className="size-3.5" /> {t("reasons.ocr")}
          </h4>
          <p className="max-h-48 overflow-y-auto whitespace-pre-wrap rounded-lg bg-white/5 p-2.5 text-[13px] leading-relaxed text-white/75">{data.ocrText}</p>
        </section>
      )}
      {similar.data && similar.data.results.length > 0 && (
        <section className="mt-5">
          <div className="mb-2 flex items-center justify-between">
            <h4 className="text-xs font-semibold uppercase tracking-wide text-white/50">{t("actions.similar")}</h4>
            <Button variant="ghost" size="sm" className="h-6 px-2 text-xs text-white/70 hover:bg-white/10 hover:text-white" onClick={() => onSimilar(item.id)}>
              See all
            </Button>
          </div>
          <div className="grid grid-cols-3 gap-1.5">
            {similar.data.results.slice(0, 9).map((s) => (
              <button key={s.id} onClick={() => onSimilar(s.id)} className="aspect-square overflow-hidden rounded-md">
                <Thumb item={s} className="size-full" rounded="rounded-md" />
              </button>
            ))}
          </div>
        </section>
      )}
      <img src={thumbUrl(item.id)} alt="" hidden />
    </aside>
  );
}

function Row({ label, children }: { label: React.ReactNode; children: React.ReactNode }) {
  return (
    <div className="flex gap-3">
      <dt className="flex w-14 shrink-0 items-center text-white/45">{label}</dt>
      <dd className="min-w-0 flex-1">{children}</dd>
    </div>
  );
}
