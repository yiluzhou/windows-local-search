// Minimal typed fetch client for the loopback host. All requests are same-origin and abortable.
import type {
  DuplicateGroup,
  FolderSuggestion,
  HomeData,
  ItemDetails,
  ModelInfo,
  ResultItem,
  RootInfo,
  SearchResponse,
  Settings,
  Status,
  TextBlock,
} from "./types";

export class ApiError extends Error {
  constructor(
    public status: number,
    message: string,
  ) {
    super(message);
  }
}

/** Fired when the session is missing/expired so the shell can show the sign-in screen. */
export const AUTH_EVENT = "ls-auth-required";

async function request<T>(method: string, url: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  const headers: Record<string, string> = {};
  let payload: BodyInit | undefined;
  if (method !== "GET") headers["X-LocalSearch"] = "1";
  if (body instanceof FormData) payload = body;
  else if (body !== undefined) {
    headers["Content-Type"] = "application/json";
    payload = JSON.stringify(body);
  }
  const res = await fetch(url, { method, headers, body: payload, signal, credentials: "same-origin" });
  if (res.status === 401) {
    window.dispatchEvent(new CustomEvent(AUTH_EVENT));
    throw new ApiError(401, "not_signed_in");
  }
  if (!res.ok) throw new ApiError(res.status, await res.text().catch(() => res.statusText));
  const type = res.headers.get("content-type") ?? "";
  return (type.includes("application/json") ? await res.json() : undefined) as T;
}

const get = <T>(url: string, signal?: AbortSignal) => request<T>("GET", url, undefined, signal);
const post = <T>(url: string, body?: unknown) => request<T>("POST", url, body ?? {});

export interface SearchParams {
  q: string;
  kind?: string;
  ext?: string;
  date?: string;
  folder?: string;
  sort?: string;
  drop?: string;
  offset?: number;
  limit?: number;
  refine?: boolean;
}

function qs(params: Record<string, string | number | boolean | undefined>) {
  const u = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== "" && v !== false) u.set(k, String(v));
  return u.toString();
}

export const api = {
  session: () => get<{ ok: boolean; version: string; dev: boolean; onboardingDone: boolean }>("/api/session"),
  search: (p: SearchParams, signal?: AbortSignal) =>
    get<SearchResponse>(`/api/search?${qs({ ...p })}`, signal),
  searchByImage: (file: Blob) => {
    const fd = new FormData();
    fd.append("image", file);
    return request<SearchResponse>("POST", "/api/search/image", fd);
  },
  similar: (id: number, signal?: AbortSignal) => get<SearchResponse>(`/api/items/${id}/similar`, signal),
  item: (id: number, signal?: AbortSignal) => get<ItemDetails>(`/api/items/${id}`, signal),
  itemText: (id: number, q: string, signal?: AbortSignal) =>
    get<{ blocks: TextBlock[]; truncated: boolean }>(`/api/items/${id}/text?${qs({ q })}`, signal),
  itemPath: (id: number) => get<{ path: string }>(`/api/items/${id}/path`),
  open: (id: number) => post(`/api/items/${id}/open`),
  reveal: (id: number) => post(`/api/items/${id}/reveal`),
  favorite: (id: number, on: boolean) => post(`/api/items/${id}/favorite`, { on }),
  home: (signal?: AbortSignal) => get<HomeData>("/api/home", signal),
  photos: (offset: number, limit: number, signal?: AbortSignal) =>
    get<{ items: ResultItem[]; total: number }>(`/api/photos?${qs({ offset, limit })}`, signal),
  photoMonths: () => get<{ month: string; count: number }[]>("/api/photos/months"),
  duplicates: () => get<DuplicateGroup[]>("/api/duplicates"),
  status: () => get<Status>("/api/status"),
  errors: () => get<{ itemId: number; name: string; stage: string; message: string; at: number }[]>("/api/errors"),
  pause: () => post("/api/index/pause"),
  resume: () => post("/api/index/resume"),
  rescan: () => post("/api/index/rescan"),
  retryFailed: () => post("/api/index/retry-failed"),
  roots: () => get<RootInfo[]>("/api/roots"),
  rootSuggestions: () => get<FolderSuggestion[]>("/api/roots/suggestions"),
  addKnownRoot: (key: string) => post<{ id: number }>("/api/roots/known", { key }),
  pickRoot: () => post<{ id?: number; path?: string; cancelled?: boolean }>("/api/roots/pick"),
  removeRoot: (id: number) => request("DELETE", `/api/roots/${id}`),
  patchRoot: (id: number, patch: { enabled?: boolean; excludes?: string[] }) => request("PATCH", `/api/roots/${id}`, patch),
  models: () => get<ModelInfo[]>("/api/models"),
  downloadModel: (id: string) => post(`/api/models/${id}/download`),
  cancelModel: (id: string) => post(`/api/models/${id}/cancel`),
  removeModel: (id: string) => request("DELETE", `/api/models/${id}`),
  settings: () => get<Settings>("/api/settings"),
  saveSettings: (s: Settings) => request<Settings>("PUT", "/api/settings", s),
  clearHistory: () => request("DELETE", "/api/history"),
  applyUpdate: () => post("/api/update/apply"),
};

export const thumbUrl = (id: number) => `/api/items/${id}/thumb`;
export const fileUrl = (id: number) => `/api/items/${id}/file`;
export const previewUrl = (id: number, size = 2048) => `/api/items/${id}/preview?size=${size}`;
