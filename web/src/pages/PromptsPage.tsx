import { useQuery } from '@tanstack/react-query'
import { ChevronRight } from 'lucide-react'
import { Link } from 'react-router'
import { useSession } from '../components/session'
import { Badge, ButtonLink, Loaded, PageHeader } from '../components/ui'
import { queries } from '../lib/api'
import { formatAgo } from '../lib/format'

export function PromptsPage() {
  const { isAdmin } = useSession()
  const prompts = useQuery(queries.prompts)
  return (
    <>
      <PageHeader
        title="Prompts"
        description="A prompt tells the model what to look for and how to write. Each repository uses the default unless you pick another."
        actions={isAdmin && <ButtonLink to="/prompts/new" variant="primary">New prompt</ButtonLink>}
      />
      <Loaded query={prompts}>
        {(items) => (
          <ul className="divide-y divide-line rounded-lg border border-line bg-surface">
            {items.map((p) => (
              <li key={p.id}>
                <Link to={`/prompts/${p.id}`} className="flex items-center gap-4 px-4 py-3 hover:bg-sunken">
                  <span className="min-w-0 flex-1">
                    <span className="flex items-center gap-2 font-medium">{p.name}{p.isDefault && <Badge>Default</Badge>}</span>
                    {p.description && <span className="block truncate text-muted">{p.description}</span>}
                  </span>
                  <span className="hidden text-right text-muted sm:block">
                    <span className="block">{p.repositoryCount === 1 ? '1 repository' : `${p.repositoryCount} repositories`}</span>
                    <span className="block">v{p.version}, edited {formatAgo(p.updatedAt)}</span>
                  </span>
                  <ChevronRight className="size-4 text-muted" aria-hidden />
                </Link>
              </li>
            ))}
          </ul>
        )}
      </Loaded>
    </>
  )
}
