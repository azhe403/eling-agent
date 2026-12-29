import type { NextConfig } from "next";

const isDev = process.env.NODE_ENV === "development";
const backendPort = process.env.ELING_BACKEND_PORT || "4417";

const nextConfig: NextConfig = {
  // Pins the demo flag at build time: a build without it inlines "0", so the demo
  // branches (and their sample data) are dropped from the normal bundle.
  env: {
    NEXT_PUBLIC_ELING_DEMO: process.env.NEXT_PUBLIC_ELING_DEMO ?? "0",
  },
  // Next.js allows the hostname the dev server was started with, plus
  // "localhost". The dev script binds 0.0.0.0, so a tab opened on
  // http://127.0.0.1:4427 is a DIFFERENT hostname and the dev server answers
  // its script requests with 403: React never hydrates, so the page renders
  // its shell and the data never arrives. Allow the loopback alias too.
  // Hostnames only - no scheme, no port - because that is what is matched.
  allowedDevOrigins: ["127.0.0.1"],
  // Use export only for production builds served by ASP.NET binary
  ...(isDev
    ? {
        async rewrites() {
          return [
            {
              source: "/api/:path*",
              destination: `http://127.0.0.1:${backendPort}/api/:path*`,
            },
          ];
        },
      }
    : {
        output: "export",
        trailingSlash: true,
      }),
  experimental: isDev
    ? {
        // The /api rewrite proxy cuts a request after 30 s by default; adding a
        // large skill store repository (a git clone) takes longer than that.
        proxyTimeout: 10 * 60 * 1000,
        // Reclaim in-memory Turbopack cache after persisting to disk
        turbopackMemoryEviction: "full",
        // GC unreachable work in memory + persistent cache (16.4.0+).
        // Expire unanchored roots after 1 day instead of the 3-day default.
        turbopackGc: {
          rootTtlMs: 24 * 60 * 60 * 1000,
        },
      }
    : {},
};

export default nextConfig;
