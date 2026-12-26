import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Bot, FolderGit2, GitPullRequest, LayoutDashboard, LogOut, MessageSquareText, Plug, Scale, Settings } from 'lucide-react'
import type { ReactNode } from 'react'
import { NavLink } from 'react-router'
import { api } from '../lib/api'
import { Logo } from './Logo'
import { useSession } from './session'

const links = [
  { to: '/', label: 'Overview', icon: LayoutDashboard },
  { to: '/reviews', label: 'Reviews', icon: GitPullRequest },
  { to: '/repositories', label: 'Repositories', icon: FolderGit2 },
  { to: '/prompts', label: 'Prompts', icon: MessageSquareText },
  { to: '/compare', label: 'Compare', icon: Scale },
  { to: '/providers', label: 'AI providers', icon: Bot },
  { to: '/github', label: 'GitHub', icon: Plug },
  { to: '/settings', label: 'Settings', icon: Settings },
]

export function Shell({ children }: { children: ReactNode }) {
  const { user } = useSession()
  const client = useQueryClient()
  const logout = useMutation({ mutationFn: () => api.post('/auth/logout'), onSuccess: () => client.resetQueries() })

  return (
    <div className="lg:grid lg:min-h-dvh lg:grid-cols-[14rem_1fr]">
      <aside className="border-b border-line bg-surface lg:sticky lg:top-0 lg:flex lg:h-dvh lg:flex-col lg:border-r lg:border-b-0">
        <div className="flex items-center justify-between px-4 py-3 lg:px-5 lg:py-5">
          <Logo />
          <button type="button" onClick={() => logout.mutate()} aria-label="Sign out" className="rounded-md p-2 text-muted hover:bg-sunken lg:hidden">
            <LogOut className="size-4" aria-hidden />
          </button>
        </div>
        <nav aria-label="Main" className="flex gap-1 overflow-x-auto px-3 pb-3 lg:flex-1 lg:flex-col lg:overflow-visible">
          {links.map(({ to, label, icon: Icon }) => (
            <NavLink
              key={to}
              to={to}
              end={to === '/'}
              className={({ isActive }) =>
                `flex shrink-0 items-center gap-2.5 rounded-md px-2.5 py-1.5 whitespace-nowrap ${isActive ? 'bg-sunken font-medium [&>svg]:text-brand' : 'text-muted hover:bg-sunken hover:text-ink'}`
              }
            >
              <Icon className="size-4" aria-hidden />
              {label}
            </NavLink>
          ))}
        </nav>
        <div className="hidden items-center justify-between gap-2 border-t border-line p-4 lg:flex">
          <div className="min-w-0">
            <p className="truncate font-medium">{user.name}</p>
            <p className="truncate text-xs text-muted">{user.role === 'admin' ? 'Admin' : user.canReview ? 'Member, can run reviews' : 'Member, read only'}</p>
          </div>
          <button type="button" onClick={() => logout.mutate()} aria-label="Sign out" className="rounded-md p-2 text-muted hover:bg-sunken">
            <LogOut className="size-4" aria-hidden />
          </button>
        </div>
      </aside>
      <main className="mx-auto w-full max-w-6xl min-w-0 px-4 py-6 lg:px-8 lg:py-8">{children}</main>
    </div>
  )
}
