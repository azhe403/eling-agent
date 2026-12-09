"use client"

import * as React from "react"
import Link from "next/link"
import {
  Brain,
  LayoutDashboard,
  Database,
  MemoryStick,
  BookOpen,
  Scale,
  FolderGit2,
  ScrollText,
  Wrench,
  Sparkles,
  FileText,
  Settings,
  SquareTerminal,
  Send,
  GitCommitHorizontal,
  FileStack,
  Activity,
  ShieldCheck,
} from "lucide-react"

import { NavMain } from "@/components/nav-main"
import { NavUser } from "@/components/nav-user"
import { ThemeToggle } from "@/components/theme-toggle"
import { useApikerPendingCount } from "@/hooks/use-apiker-approvals"
import { useDbApprovalPendingCount } from "@/hooks/use-db-approvals"
import { useHostIdentity } from "@/hooks/use-host-identity"
import {
  Sidebar,
  SidebarContent,
  SidebarFooter,
  SidebarHeader,
  SidebarMenu,
  SidebarMenuButton,
  SidebarMenuItem,
  SidebarRail,
} from "@/components/ui/sidebar"

const navMain = [
  {
    title: "Dashboard",
    url: "/dashboard",
    icon: <LayoutDashboard className="size-4" />,
  },
  {
    title: "Workspaces",
    url: "/dashboard/workspaces",
    icon: <FolderGit2 className="size-4" />,
  },
  {
    title: "Codebase",
    url: "/dashboard/codebase",
    icon: <BookOpen className="size-4" />,
  },
  {
    title: "Commit Lease",
    url: "/dashboard/commit-lease",
    icon: <GitCommitHorizontal className="size-4" />,
  },
  {
    title: "Memories",
    url: "/dashboard/memories",
    icon: <MemoryStick className="size-4" />,
  },
  {
    title: "Skills",
    url: "/dashboard/skills",
    icon: <Sparkles className="size-4" />,
  },
  {
    title: "Docs",
    url: "/dashboard/docs",
    icon: <FileStack className="size-4" />,
  },
  {
    title: "Audit Trail",
    url: "/dashboard/audit-trail",
    icon: <ScrollText className="size-4" />,
  },
  {
    title: "Logs",
    url: "/dashboard/logs",
    icon: <FileText className="size-4" />,
  },
  {
    title: "Databases",
    url: "/dashboard/databases",
    icon: <Database className="size-4" />,
  },
  {
    title: "Approvals",
    url: "/dashboard/approvals",
    icon: <ShieldCheck className="size-4" />,
  },
  {
    title: "Judge",
    url: "/dashboard/judge",
    icon: <Scale className="size-4" />,
  },
  {
    title: "Tools",
    url: "/dashboard/tools",
    icon: <Wrench className="size-4" />,
  },
  {
    title: "Shell",
    url: "/dashboard/shell",
    icon: <SquareTerminal className="size-4" />,
  },
  {
    title: "Shell Jobs",
    url: "/dashboard/shell-jobs",
    icon: <Activity className="size-4" />,
  },
  {
    title: "Apiker",
    url: "/dashboard/apiker",
    icon: <Send className="size-4" />,
  },
  {
    title: "Settings",
    url: "/dashboard/settings",
    icon: <Settings className="size-4" />,
  },
]

export function AppSidebar({ ...props }: React.ComponentProps<typeof Sidebar>) {
  // Name and email follow the machine's global git config.
  const { name, email } = useHostIdentity()
  const apikerWaiting = useApikerPendingCount()
  const approvalsWaiting = useDbApprovalPendingCount()
  const items = navMain.map((item) => {
    if (item.url === "/dashboard/apiker") return { ...item, badge: apikerWaiting }
    if (item.url === "/dashboard/approvals") return { ...item, badge: approvalsWaiting }
    return item
  })
  const user = {
    name,
    email,
    avatar: "",
  }

  return (
    <Sidebar collapsible="icon" {...props}>
      <SidebarHeader>
        <SidebarMenu>
          <SidebarMenuItem>
            <SidebarMenuButton size="lg" render={<Link href="/dashboard/" />}>
              <div className="flex aspect-square size-8 items-center justify-center rounded-lg bg-sidebar-primary text-sidebar-primary-foreground">
                <Brain className="size-4" />
              </div>
              <div className="flex flex-col gap-0.5 leading-none">
                <span className="font-medium">Eling</span>
                <span className="text-xs text-muted-foreground">Memory Platform</span>
              </div>
            </SidebarMenuButton>
          </SidebarMenuItem>
        </SidebarMenu>
      </SidebarHeader>
      <SidebarContent>
        <NavMain items={items} />
      </SidebarContent>
      <SidebarFooter className="gap-2">
        <div className="px-1 group-data-[collapsible=icon]:hidden">
          <ThemeToggle />
        </div>
        <NavUser user={user} />
      </SidebarFooter>
      <SidebarRail />
    </Sidebar>
  )
}
