import {
  FileArchive,
  FileAudio,
  FileCode2,
  FileImage,
  FileSpreadsheet,
  FileText,
  FileVideo,
  File,
  Folder,
  Mail,
  Presentation,
  Cog,
} from "lucide-react";
import type { Kind } from "@/api/types";
import { cn } from "@/lib/utils";

const styles: Record<Kind, { icon: typeof File; color: string }> = {
  folder: { icon: Folder, color: "text-amber-500 bg-amber-500/10" },
  image: { icon: FileImage, color: "text-sky-500 bg-sky-500/10" },
  video: { icon: FileVideo, color: "text-rose-500 bg-rose-500/10" },
  audio: { icon: FileAudio, color: "text-fuchsia-500 bg-fuchsia-500/10" },
  document: { icon: FileText, color: "text-blue-600 bg-blue-600/10" },
  spreadsheet: { icon: FileSpreadsheet, color: "text-emerald-600 bg-emerald-600/10" },
  presentation: { icon: Presentation, color: "text-orange-500 bg-orange-500/10" },
  code: { icon: FileCode2, color: "text-violet-500 bg-violet-500/10" },
  archive: { icon: FileArchive, color: "text-yellow-600 bg-yellow-600/10" },
  executable: { icon: Cog, color: "text-slate-500 bg-slate-500/10" },
  email: { icon: Mail, color: "text-cyan-600 bg-cyan-600/10" },
  other: { icon: File, color: "text-slate-500 bg-slate-500/10" },
};

export function FileIcon({ kind, ext, className, size = "md" }: { kind: Kind; ext?: string; className?: string; size?: "sm" | "md" | "lg" }) {
  const s = ext === "pdf" ? { icon: FileText, color: "text-red-600 bg-red-600/10" } : styles[kind] ?? styles.other;
  const Icon = s.icon;
  const box = size === "sm" ? "size-8 rounded-lg [&_svg]:size-4" : size === "lg" ? "size-14 rounded-2xl [&_svg]:size-7" : "size-10 rounded-xl [&_svg]:size-5";
  return (
    <div className={cn("grid shrink-0 place-items-center", box, s.color, className)}>
      <Icon />
    </div>
  );
}
