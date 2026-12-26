import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ChevronRight, Lock, RefreshCw } from 'lucide-react'
import { useState } from 'react'
import { Link } from 'react-router'
import { useSession } from '../components/session'
import { Badge, Button, ButtonLink, EmptyState, ErrorNote, Input, Loaded, PageHeader, Toggle } from '../components/ui'
import { api, queries } from '../lib/api'
import { formatAgo, plural } from '../lib/format'
import type { Repository } from '../lib/types'

export function RepositoriesPage() {
  const { isAdmin } = useSession()
  const client = useQueryClient()
  const repositories = useQuery(queries.repositories)
  const github = useQuery(queries.github)
  const [search, setSearch] = useState('')
  const sync = useMutation({
    mutationFn: () => api.post('/github/sync'),
    onSuccess: () => Promise.all([client.invalidateQueries({ queryKey: ['repositories'] }), client.invalidateQueries({ queryKey: ['github'] })]),
  })
  const toggle = useMutation({
    mutationFn: ({ repo, enabled }: { repo: Repository; enabled: boolean }) => api.put(`/repositories/${repo.id}`, { ...repo.settings, enabled }),
    onSettled: () => client.invalidateQueries({ queryKey: ['repositories'] }),
  })

  return (
    <>
      <PageHeader
        title="Repositories"
        description="New pull requests are reviewed in the repositories you turn on."
        actions={isAdmin && github.data?.app && (
          <>
            <Button pending={sync.isPending} onClick={() => sync.mutate()}>{!sync.isPending && <RefreshCw className="size-4" aria-hidden />}Sync</Button>
            <a href={github.data.app.installUrl} className="inline-flex h-9 items-center rounded-md border border-line-strong bg-surface px-3.5 font-medium hover:bg-sunken">Manage access</a>
          </>
        )}
      />
      <div className="mb-4 empty:hidden"><ErrorNote error={sync.error ?? toggle.error} /></div>
      <Loaded query={repositories}>
        {(all) => {
          if (all.length === 0)
            return (
              <div className="rounded-lg border border-line bg-surface">
                <EmptyState title="No repositories yet" action={<ButtonLink to="/github" variant="primary">Go to GitHub setup</ButtonLink>}>
                  Connect GitHub and install the app to see your repositories here.
                </EmptyState>
              </div>
            )
          const shown = all
            .filter((r) => r.fullName.toLowerCase().includes(search.toLowerCase()) && (r.accessible || r.reviewCount > 0))
            .toSorted((a, b) => Number(b.settings.enabled) - Number(a.settings.enabled))
          return (
            <>
              <Input type="search" aria-label="Search repositories" placeholder="Search" className="mb-4 !w-64" value={search} onChange={(e) => setSearch(e.target.value)} />
              <ul className="divide-y divide-line rounded-lg border border-line bg-surface">
                {shown.length === 0 && <li><EmptyState title="No matching repositories" /></li>}
                {shown.map((repo) => (
                  <li key={repo.id} className="flex items-center gap-4 pl-4 hover:bg-sunken">
                    <Toggle
                      label={`Review ${repo.fullName}`}
                      hideLabel
                      checked={repo.settings.enabled && repo.accessible}
                      disabled={!isAdmin || !repo.accessible || (toggle.isPending && toggle.variables.repo.id === repo.id)}
                      onChange={(enabled) => toggle.mutate({ repo, enabled })}
                    />
                    <Link to={`/repositories/${repo.id}`} className="flex min-w-0 flex-1 items-center gap-3 py-3 pr-4">
                      <span className="min-w-0 flex-1">
                        <span className="flex items-center gap-2 font-medium">
                          <span className="truncate">{repo.fullName}</span>
                          {repo.private && <Lock className="size-3.5 shrink-0 text-muted" aria-label="Private" />}
                          {!repo.accessible && <Badge tone="bad">No access</Badge>}
                        </span>
                        <span className="block text-muted">{repo.lastReviewAt ? `${plural(repo.reviewCount, 'review')}, last ${formatAgo(repo.lastReviewAt)}` : 'Not reviewed yet'}</span>
                      </span>
                      <ChevronRight className="size-4 text-muted" aria-hidden />
                    </Link>
                  </li>
                ))}
              </ul>
            </>
          )
        }}
      </Loaded>
    </>
  )
}
