import { StrictMode, useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import { createBrowserRouter, Navigate, RouterProvider, useLocation } from "react-router";
import { QueryClient, QueryClientProvider, useQuery } from "@tanstack/react-query";
import { Toaster } from "sonner";
import { Lock } from "lucide-react";
import "./styles/index.css";
import { initI18n } from "./i18n";
import { applyTheme, watchSystemTheme } from "./lib/theme";
import { api, AUTH_EVENT } from "./api/client";
import { AppShell } from "./app/AppShell";
import { HomePage } from "./pages/HomePage";
import { SearchPage } from "./pages/SearchPage";
import { PhotosPage } from "./pages/PhotosPage";
import { DocumentsPage } from "./pages/DocumentsPage";
import { DuplicatesPage } from "./pages/DuplicatesPage";
import { IndexingPage } from "./pages/IndexingPage";
import { SettingsPage } from "./pages/SettingsPage";
import { WelcomePage } from "./pages/WelcomePage";
import { TooltipProvider } from "./components/ui";
import { useTranslation } from "react-i18next";

applyTheme();
watchSystemTheme();
initI18n((localStorage.getItem("ls-lang") as "auto" | "en" | "zh") ?? "auto");

const queryClient = new QueryClient({
  defaultOptions: { queries: { retry: (n, e) => n < 1 && !(e instanceof Error && e.message === "not_signed_in"), refetchOnWindowFocus: false } },
});

/** Requires a session; first run goes to the welcome wizard. */
function Gate({ children }: { children: React.ReactNode }) {
  const [unauthorized, setUnauthorized] = useState(false);
  const location = useLocation();
  const session = useQuery({ queryKey: ["session"], queryFn: api.session, retry: false, staleTime: Infinity });
  useEffect(() => {
    const on = () => setUnauthorized(true);
    window.addEventListener(AUTH_EVENT, on);
    return () => window.removeEventListener(AUTH_EVENT, on);
  }, []);
  useEffect(() => {
    if (session.data) {
      void api.settings().then((s) => {
        localStorage.setItem("ls-lang", s.language);
        initI18n(s.language);
      });
    }
  }, [session.data]);
  if (unauthorized || session.isError) return <SignIn />;
  if (!session.data) return null;
  if (!session.data.onboardingDone && location.pathname !== "/welcome" && !sessionStorage.getItem("ls-welcome-seen")) {
    return <Navigate to="/welcome" replace />;
  }
  return <>{children}</>;
}

function SignIn() {
  const { t } = useTranslation();
  return (
    <div className="grid h-full place-items-center px-6">
      <div className="max-w-md text-center">
        <div className="mx-auto mb-5 grid size-14 place-items-center rounded-2xl bg-accent-soft text-accent">
          <Lock className="size-7" />
        </div>
        <h1 className="text-xl font-semibold">{t("signin.title")}</h1>
        <p className="mt-2 text-sm leading-relaxed text-muted">{t("signin.hint")}</p>
      </div>
    </div>
  );
}

const router = createBrowserRouter([
  { path: "/welcome", element: <Gate><WelcomePage /></Gate> },
  {
    path: "/",
    element: (
      <Gate>
        <AppShell />
      </Gate>
    ),
    children: [
      { index: true, element: <HomePage /> },
      { path: "search", element: <SearchPage /> },
      { path: "photos", element: <PhotosPage /> },
      { path: "documents", element: <DocumentsPage /> },
      { path: "duplicates", element: <DuplicatesPage /> },
      { path: "indexing", element: <IndexingPage /> },
      { path: "settings", element: <SettingsPage /> },
      { path: "*", element: <Navigate to="/" replace /> },
    ],
  },
]);

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <TooltipProvider>
        <RouterProvider router={router} />
        <Toaster position="bottom-right" richColors closeButton toastOptions={{ className: "!rounded-xl" }} />
      </TooltipProvider>
    </QueryClientProvider>
  </StrictMode>,
);
