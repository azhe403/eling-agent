import type { Metadata } from "next";
import { Geist, Geist_Mono } from "next/font/google";
import { InlineScript } from "@/components/inline-script";
import { DemoBadge } from "@/components/ui/demo-badge";
import { ThemeProvider } from "@/components/theme-provider";
import { getSidebarInlineScript } from "@/lib/sidebar-state";
import { APP_TITLE } from "@/lib/page-title";
import "./globals.css";

const geistSans = Geist({
  variable: "--font-geist-sans",
  subsets: ["latin"],
});

const geistMono = Geist_Mono({
  variable: "--font-geist-mono",
  subsets: ["latin"],
});

export const metadata: Metadata = {
  // Default for the routes that name no page of their own (the "/" redirect
  // and the 404). Every page below /dashboard sets its own title.
  title: APP_TITLE,
  description: "Eling platform dashboard",
};

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return (
    <html
      lang="en"
      className={`${geistSans.variable} ${geistMono.variable} h-full antialiased`}
      suppressHydrationWarning
    >
      <head>
        <InlineScript html={getSidebarInlineScript()} />
      </head>
      <body className="min-h-full flex flex-col">
        <ThemeProvider
          attribute="class"
          defaultTheme="system"
          enableSystem
          storageKey="eling-theme"
          disableTransitionOnChange
        >
          {children}
          <DemoBadge />
        </ThemeProvider>
      </body>
    </html>
  );
}

