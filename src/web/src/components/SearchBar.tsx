import { forwardRef, useImperativeHandle, useRef, type KeyboardEvent } from "react";
import { useTranslation } from "react-i18next";
import { Camera, Loader2, Search, Sparkles, X } from "lucide-react";
import { cn } from "@/lib/utils";
import { Kbd, Tooltip } from "./ui";

export interface SearchBarHandle {
  focus: () => void;
}

interface Props {
  value: string;
  onChange: (v: string) => void;
  onSubmit?: (v: string) => void;
  onImage?: (file: File) => void;
  onArrowDown?: () => void;
  ai?: boolean;
  busy?: boolean;
  size?: "hero" | "normal";
  autoFocus?: boolean;
  className?: string;
}

/** The smart search box: plain keywords or natural language, plus search-by-image. */
export const SearchBar = forwardRef<SearchBarHandle, Props>(function SearchBar(
  { value, onChange, onSubmit, onImage, onArrowDown, ai, busy, size = "normal", autoFocus, className },
  ref,
) {
  const { t } = useTranslation();
  const input = useRef<HTMLInputElement>(null);
  const file = useRef<HTMLInputElement>(null);
  useImperativeHandle(ref, () => ({ focus: () => input.current?.focus() }), []);
  const hero = size === "hero";

  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === "Enter") onSubmit?.(value);
    else if (e.key === "Escape" && value) {
      e.preventDefault();
      onChange("");
    } else if (e.key === "ArrowDown") {
      e.preventDefault();
      onArrowDown?.();
    }
  };

  return (
    <div
      className={cn(
        "group relative flex w-full items-center gap-2 rounded-2xl border bg-elevated transition-all",
        hero ? "h-16 px-5 shadow-card" : "h-12 px-4 shadow-soft",
        ai ? "border-transparent ai-ring" : "border-line focus-within:border-accent/60 focus-within:shadow-card",
        className,
      )}
    >
      <Tooltip content={ai ? t("search.aiHint") : t("nav.search")}>
        <span className={cn("grid shrink-0 place-items-center", hero ? "size-7" : "size-6")}>
          {busy ? (
            <Loader2 className="size-5 animate-spin text-muted" />
          ) : ai ? (
            <Sparkles className={cn("ai-text text-[color:var(--ai-to)] animate-sparkle", hero ? "size-6" : "size-5")} />
          ) : (
            <Search className={cn("text-muted", hero ? "size-6" : "size-5")} />
          )}
        </span>
      </Tooltip>
      <input
        ref={input}
        value={value}
        autoFocus={autoFocus}
        onChange={(e) => onChange(e.target.value)}
        onKeyDown={onKeyDown}
        onPaste={(e) => {
          const img = [...e.clipboardData.files].find((f) => f.type.startsWith("image/"));
          if (img && onImage) {
            e.preventDefault();
            onImage(img);
          }
        }}
        placeholder={hero ? t("search.placeholder") : t("search.placeholder")}
        spellCheck={false}
        autoComplete="off"
        aria-label={t("nav.search")}
        className={cn("min-w-0 flex-1 bg-transparent outline-none placeholder:text-subtle", hero ? "text-xl" : "text-[15px]")}
      />
      {value && (
        <button
          onClick={() => {
            onChange("");
            input.current?.focus();
          }}
          aria-label="Clear"
          className="grid size-7 place-items-center rounded-full text-subtle hover:bg-hover hover:text-fg"
        >
          <X className="size-4" />
        </button>
      )}
      {onImage && (
        <>
          <Tooltip content={t("search.byImage")}>
            <button
              onClick={() => file.current?.click()}
              aria-label={t("search.byImage")}
              className="grid size-8 place-items-center rounded-full text-muted hover:bg-hover hover:text-fg"
            >
              <Camera className="size-[18px]" />
            </button>
          </Tooltip>
          <input
            ref={file}
            type="file"
            accept="image/*"
            hidden
            onChange={(e) => {
              const f = e.target.files?.[0];
              if (f) onImage(f);
              e.target.value = "";
            }}
          />
        </>
      )}
      {!value && !hero && (
        <span className="hidden items-center gap-1 sm:flex">
          <Kbd>Ctrl</Kbd>
          <Kbd>K</Kbd>
        </span>
      )}
    </div>
  );
});
