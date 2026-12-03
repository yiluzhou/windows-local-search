import { useTranslation } from "react-i18next";
import { ArrowDownUp, Calendar, FileType2, Folder, Image as ImageIcon, MinusCircle, Ruler, Sparkles, Wand2, X } from "lucide-react";
import type { Chip, Plan } from "@/api/types";
import { cn } from "@/lib/utils";
import { Button } from "./ui";

const icons: Record<Chip["type"], typeof Sparkles> = {
  kind: ImageIcon,
  extension: FileType2,
  date: Calendar,
  folder: Folder,
  size: Ruler,
  sort: ArrowDownUp,
  semantic: Sparkles,
  exclude: MinusCircle,
};

/** Shows how the request was understood. Each chip can be removed to relax the search. */
export function PlanChips({
  plan,
  onDrop,
  canRefine,
  refining,
  onRefine,
}: {
  plan: Plan;
  onDrop: (type: Chip["type"]) => void;
  canRefine?: boolean;
  refining?: boolean;
  onRefine?: () => void;
}) {
  const { t } = useTranslation();
  const chips = plan.chips.filter((c) => c.type !== "semantic" || plan.isNatural || plan.chips.length > 1);
  if (chips.length === 0 && !canRefine && plan.source !== "llm") return null;
  return (
    <div className="flex flex-wrap items-center gap-1.5 animate-fade-in">
      {plan.source === "llm" && (
        <span className="mr-1 inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-xs font-medium ai-text">
          <Wand2 className="size-3.5 text-[color:var(--ai-to)]" /> AI
        </span>
      )}
      {chips.map((c, i) => {
        const Icon = icons[c.type];
        const semantic = c.type === "semantic";
        return (
          <span
            key={`${c.type}-${i}`}
            className={cn(
              "group inline-flex max-w-[28rem] items-center gap-1.5 rounded-full border py-1 pl-2.5 pr-1 text-[13px]",
              semantic ? "border-transparent bg-accent-soft text-accent" : "border-line bg-elevated text-fg",
            )}
          >
            <Icon className={cn("size-3.5 shrink-0", semantic ? "" : "text-muted")} />
            <span className="truncate">{semantic ? `“${c.label}”` : c.label}</span>
            <button
              onClick={() => onDrop(c.type)}
              aria-label={`Remove ${c.label}`}
              className="grid size-5 shrink-0 place-items-center rounded-full opacity-60 hover:bg-hover hover:opacity-100"
            >
              <X className="size-3" />
            </button>
          </span>
        );
      })}
      {canRefine && onRefine && (
        <Button variant="ghost" size="sm" onClick={onRefine} disabled={refining} className="h-7 rounded-full px-2.5 text-[13px]">
          <Wand2 className="text-[color:var(--ai-to)]" />
          <span className="ai-text font-medium">{refining ? t("search.thinking") : t("search.understandBetter")}</span>
        </Button>
      )}
    </div>
  );
}
