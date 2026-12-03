// Types mirroring the host's JSON contract (src/LocalSearch.App/**/Dtos). Keep in sync.

export type Kind =
  | "other"
  | "folder"
  | "image"
  | "video"
  | "audio"
  | "document"
  | "spreadsheet"
  | "presentation"
  | "code"
  | "archive"
  | "executable"
  | "email";

export interface Span {
  start: number;
  length: number;
}

export interface Snippet {
  text: string;
  highlights: Span[];
  page?: number;
  source: "text" | "ocr" | "caption" | "title";
}

export interface Reason {
  type: "name" | "content" | "ocr" | "caption" | "visual" | "meaning" | "similar";
  label: string;
  score?: number;
}

export interface ResultItem {
  id: number;
  name: string;
  folder: string;
  kind: Kind;
  ext: string;
  size: number;
  modified: number;
  taken?: number;
  width?: number;
  height?: number;
  hasThumb: boolean;
  score: number;
  reasons: Reason[];
  snippet?: Snippet;
}

export interface Chip {
  type: "kind" | "extension" | "date" | "folder" | "size" | "sort" | "semantic" | "exclude";
  label: string;
  value?: string;
}

export interface Plan {
  raw: string;
  chips: Chip[];
  terms: string[];
  semantic?: string;
  kinds: string[];
  isNatural: boolean;
  confidence: number;
  source: "rules" | "llm";
  sort?: string;
}

export interface Facet {
  key: string;
  label: string;
  count: number;
}

export interface SearchResponse {
  plan: Plan;
  results: ResultItem[];
  total: number;
  offset: number;
  facets: { kinds: Facet[]; years: Facet[]; extensions: Facet[] };
  tookMs: number;
  notices: string[];
  canRefine: boolean;
}

export interface ItemDetails {
  item: ResultItem;
  path: string;
  camera?: string;
  lens?: string;
  latitude?: number;
  longitude?: number;
  title?: string;
  author?: string;
  pages?: number;
  bodyPreview?: string;
  ocrText?: string;
  caption?: string;
  favorite: boolean;
  copies: number;
  exists: boolean;
}

export interface TextBlock {
  source: "text" | "ocr" | "caption" | "title";
  page?: number;
  text: string;
  highlights: Span[];
}

export interface StageStatus {
  pending: number;
  done: number;
  failed: number;
}

export interface ModelInfo {
  id: string;
  purpose: "ImageSearch" | "DocumentSearch" | "Captions" | "QueryPlanner";
  name: string;
  description: string;
  license: string;
  totalBytes: number;
  state: "notinstalled" | "downloading" | "installed" | "failed";
  downloadedBytes: number;
  error?: string;
}

export interface RootInfo {
  id: number;
  path: string;
  label: string;
  enabled: boolean;
  lastScan?: number;
  excludes: string[];
  exists: boolean;
}

export interface InFlight {
  pass: string;
  name: string;
  seconds: number;
}

export interface Status {
  indexing: {
    paused: boolean;
    scanning: boolean;
    scanningRoot?: string;
    discovered: number;
    currentStage?: string;
    processed: number;
    itemsPerMinute: number;
    startedAt: string;
    inFlight: InFlight[];
  };
  items: number;
  folders: number;
  bytes: number;
  byKind: Record<string, number>;
  stages: Record<"thumb" | "embed" | "ocr" | "text" | "textvec" | "caption", StageStatus>;
  imageVectors: number;
  chunkVectors: number;
  models: ModelInfo[];
  roots: RootInfo[];
  ai: {
    imageSearch: boolean;
    documentSearch: boolean;
    ocr: boolean;
    ocrLanguages: string[];
    captions: boolean;
    planner: boolean;
  };
  version: string;
  updateReady?: string;
}

export interface Settings {
  cpuBudget: "Eco" | "Balanced" | "Max";
  ocrEnabled: boolean;
  captionsEnabled: boolean;
  plannerEnabled: boolean;
  plannerModel?: string;
  closeToTray: boolean;
  startAtLogin: boolean;
  hotkey: string;
  onboardingDone: boolean;
  language: "auto" | "en" | "zh";
  saveHistory: boolean;
}

export interface FolderSuggestion {
  key: string;
  label: string;
  path: string;
  exists: boolean;
  added: boolean;
}

export interface HomeData {
  recent: ResultItem[];
  onThisDay: ResultItem[];
  history: string[];
}

export interface DuplicateGroup {
  key: string;
  size: number;
  count: number;
  wasted: number;
  items: ResultItem[];
}
