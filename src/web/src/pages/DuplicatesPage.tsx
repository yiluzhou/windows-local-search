import { useTranslation } from "react-i18next";
import { useQuery } from "@tanstack/react-query";
import { Copy, FolderOpen } from "lucide-react";
import { api } from "@/api/client";
import { Card, EmptyState, IconButton, Skeleton } from "@/components/ui";
import { FileIcon } from "@/components/FileIcon";
import { Thumb, useItemActions } from "@/components/results";
import { formatBytes, formatDate } from "@/lib/utils";

export function DuplicatesPage() {
  const { t } = useTranslation();
  const groups = useQuery({ queryKey: ["duplicates"], queryFn: api.duplicates, staleTime: 60_000 });
  const actions = useItemActions();
  const wasted = (groups.data ?? []).reduce((n, g) => n + g.wasted, 0);
  return (
    <div className="thin-scroll h-full overflow-y-auto">
      <div className="mx-auto max-w-5xl px-8 py-8">
        <h1 className="font-[family-name:var(--font-display)] text-2xl font-semibold">{t("duplicates.title")}</h1>
        <p className="mt-1 text-sm text-muted">
          {t("duplicates.subtitle")} {wasted > 0 && <span className="font-medium text-fg">{t("duplicates.wasted", { size: formatBytes(wasted) })}</span>}
        </p>
        <div className="mt-6 space-y-3">
          {groups.isLoading ? (
            [0, 1, 2].map((i) => <Skeleton key={i} className="h-28" />)
          ) : !groups.data?.length ? (
            <EmptyState icon={<Copy />} title={t("duplicates.none")} />
          ) : (
            groups.data.map((g) => (
              <Card key={g.key} className="p-4">
                <div className="mb-3 flex items-center gap-3">
                  {g.items[0]?.hasThumb ? <Thumb item={g.items[0]} className="size-12" /> : g.items[0] && <FileIcon kind={g.items[0].kind} ext={g.items[0].ext} />}
                  <div className="min-w-0 flex-1">
                    <div className="truncate text-sm font-semibold">{g.items[0]?.name}</div>
                    <div className="text-xs text-muted">
                      {g.count} copies · {formatBytes(g.size)} each · {formatBytes(g.wasted)} extra
                    </div>
                  </div>
                </div>
                <ul className="space-y-1">
                  {g.items.map((it) => (
                    <li key={it.id} className="group flex items-center gap-3 rounded-lg px-2 py-1.5 text-[13px] hover:bg-hover">
                      <span className="min-w-0 flex-1 truncate text-muted" title={it.folder}>
                        {it.folder}\<span className="text-fg">{it.name}</span>
                      </span>
                      <span className="shrink-0 text-xs text-subtle">{formatDate(it.modified)}</span>
                      <IconButton label={t("actions.reveal")} size="iconSm" className="opacity-0 group-hover:opacity-100" onClick={() => actions.reveal(it.id)}>
                        <FolderOpen />
                      </IconButton>
                    </li>
                  ))}
                </ul>
              </Card>
            ))
          )}
        </div>
      </div>
    </div>
  );
}
