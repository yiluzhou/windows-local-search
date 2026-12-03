import { useEffect, useState } from "react";
import { keepPreviousData, useInfiniteQuery, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, type SearchParams } from "./client";
import type { Settings, Status } from "./types";

export function useSearch(params: SearchParams | null) {
  return useQuery({
    queryKey: ["search", params],
    queryFn: ({ signal }) => api.search(params!, signal),
    enabled: !!params && (params.q.trim().length > 0 || !!params.kind || !!params.date),
    placeholderData: keepPreviousData,
    staleTime: 30_000,
  });
}

/** Paged search for the dedicated image/document tabs (infinite scroll). */
export function useSearchPages(params: SearchParams | null, pageSize = 120) {
  return useInfiniteQuery({
    queryKey: ["search-pages", params, pageSize],
    queryFn: ({ signal, pageParam }) => api.search({ ...params!, offset: pageParam, limit: pageSize }, signal),
    initialPageParam: 0,
    getNextPageParam: (last) => (last.offset + last.results.length < last.total ? last.offset + last.results.length : undefined),
    enabled: !!params && (params.q.trim().length > 0 || !!params.kind || !!params.ext),
    staleTime: 30_000,
  });
}

export function useItem(id: number | null) {
  return useQuery({ queryKey: ["item", id], queryFn: ({ signal }) => api.item(id!, signal), enabled: id != null, staleTime: 10_000 });
}

export function useItemText(id: number | null, q: string, enabled = true) {
  return useQuery({
    queryKey: ["item-text", id, q],
    queryFn: ({ signal }) => api.itemText(id!, q, signal),
    enabled: id != null && enabled,
    staleTime: 60_000,
  });
}

export function useSimilar(id: number | null) {
  return useQuery({ queryKey: ["similar", id], queryFn: ({ signal }) => api.similar(id!, signal), enabled: id != null, staleTime: 60_000 });
}

export function useHome() {
  return useQuery({ queryKey: ["home"], queryFn: ({ signal }) => api.home(signal), staleTime: 30_000 });
}

export function useSettings() {
  return useQuery({ queryKey: ["settings"], queryFn: api.settings, staleTime: Infinity });
}

export function useSaveSettings() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: (s: Settings) => api.saveSettings(s),
    onMutate: (s) => qc.setQueryData(["settings"], s),
    onSuccess: (s) => qc.setQueryData(["settings"], s),
  });
}

/** Live status over Server-Sent Events, with polling fallback. */
export function useStatus(): Status | undefined {
  const qc = useQueryClient();
  const query = useQuery({ queryKey: ["status"], queryFn: api.status, staleTime: 5_000, refetchInterval: 15_000 });
  useEffect(() => {
    let es: EventSource | null = null;
    let retry: number | undefined;
    const connect = () => {
      es = new EventSource("/api/events");
      es.addEventListener("status", (e) => {
        try {
          qc.setQueryData(["status"], JSON.parse((e as MessageEvent).data));
        } catch {
          /* ignore malformed */
        }
      });
      es.onerror = () => {
        es?.close();
        retry = window.setTimeout(connect, 5000);
      };
    };
    connect();
    return () => {
      es?.close();
      if (retry) window.clearTimeout(retry);
    };
  }, [qc]);
  return query.data;
}

export function useDebounced<T>(value: T, ms: number): T {
  const [v, setV] = useState(value);
  useEffect(() => {
    const t = window.setTimeout(() => setV(value), ms);
    return () => window.clearTimeout(t);
  }, [value, ms]);
  return v;
}

export function useMediaQuery(query: string) {
  const [matches, setMatches] = useState(() => window.matchMedia(query).matches);
  useEffect(() => {
    const m = window.matchMedia(query);
    const on = () => setMatches(m.matches);
    m.addEventListener("change", on);
    return () => m.removeEventListener("change", on);
  }, [query]);
  return matches;
}

export function useElementWidth<T extends HTMLElement>(ref: React.RefObject<T | null>) {
  const [width, setWidth] = useState(0);
  useEffect(() => {
    if (!ref.current) return;
    const ro = new ResizeObserver(([entry]) => setWidth(entry!.contentRect.width));
    ro.observe(ref.current);
    return () => ro.disconnect();
  }, [ref]);
  return width;
}

type ImageSearchState = { pending?: boolean; data?: import("./types").SearchResponse; error?: boolean };

/** Search-by-image runs from any page; the result lives in the query cache for the Search page. */
export function useRunImageSearch() {
  const qc = useQueryClient();
  return async (file: File) => {
    qc.setQueryData<ImageSearchState>(["image-search"], { pending: true });
    try {
      qc.setQueryData<ImageSearchState>(["image-search"], { data: await api.searchByImage(file) });
    } catch {
      qc.setQueryData<ImageSearchState>(["image-search"], { error: true });
    }
  };
}

export function useImageSearchState() {
  return useQuery<ImageSearchState>({ queryKey: ["image-search"], queryFn: () => ({}), enabled: false, staleTime: Infinity }).data;
}
