import {
  isRouteErrorResponse,
  Links,
  Meta,
  Outlet,
  Scripts,
  ScrollRestoration,
} from "react-router";

import type { Route } from "./+types/root";
import { ThemeProvider } from "~/contexts/theme-context";
import { AuthProvider } from "~/contexts/auth-context";
import { TruncateTooltipLayer } from "~/components/common/TruncateTooltip";
import materialSymbolsOutlinedUrl from "./assets/fonts/material-symbols/material-symbols-outlined.woff2?url";
import "./app.css";

export const links: Route.LinksFunction = () => [
  {
    rel: "preload",
    href: materialSymbolsOutlinedUrl,
    as: "font",
    type: "font/woff2",
    crossOrigin: "anonymous",
  },
];

export function Layout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="fa" dir="rtl" suppressHydrationWarning>
      <head>
        <meta charSet="utf-8" />
        <meta name="viewport" content="width=device-width, initial-scale=1" />
        <script
          dangerouslySetInnerHTML={{
            __html: `(function(){try{var t=localStorage.getItem("theme");if(t==="dark"||(!t&&window.matchMedia("(prefers-color-scheme:dark)").matches))document.documentElement.classList.add("dark")}catch(e){}})()`,
          }}
        />
        <Meta />
        <Links />
      </head>
      <body>
        <ThemeProvider>
          <AuthProvider>{children}</AuthProvider>
        </ThemeProvider>
        <TruncateTooltipLayer />
        <ScrollRestoration />
        <Scripts />
      </body>
    </html>
  );
}

export default function App() {
  return <Outlet />;
}

export function ErrorBoundary({ error }: Route.ErrorBoundaryProps) {
  let message = "Oops!";
  let details = "An unexpected error occurred.";
  let stack: string | undefined;

  if (isRouteErrorResponse(error)) {
    message = error.status === 404 ? "404" : "Error";
    details =
      error.status === 404
        ? "The requested page could not be found."
        : error.statusText || details;
  } else if (import.meta.env.DEV && error && error instanceof Error) {
    details = error.message;
    stack = error.stack;
  }

  return (
    <main className="flex min-h-screen items-center justify-center bg-white p-4 dark:bg-gray-950">
      <div className="text-center">
        <h1 className="text-2xl font-semibold text-gray-900 dark:text-white">{message}</h1>
        <p className="mt-2 text-gray-500 dark:text-gray-400">{details}</p>
        {stack && (
          <pre className="mt-4 w-full max-w-xl overflow-x-auto rounded-lg bg-gray-100 p-4 text-left text-sm dark:bg-gray-900">
            <code className="text-gray-700 dark:text-gray-300">{stack}</code>
          </pre>
        )}
      </div>
    </main>
  );
}
