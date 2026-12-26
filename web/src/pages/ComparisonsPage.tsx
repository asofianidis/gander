import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ChevronRight } from 'lucide-react'
import { type SubmitEvent, useState } from 'react'
import { Link, useNavigate } from 'react-router'
import { ModelPicker } from '../components/ModelPicker'
import { useSession } from '../components/session'
import { Button, ButtonLink, Card, EmptyState, ErrorNote, Field, Input, Loaded, PageHeader, Select } from '../components/ui'
import { api, queries } from '../lib/api'
import { parseNumbers } from '../lib/compare'
import { formatAgo, plural } from '../lib/format'

export function ComparisonsPage() {
  const { canReview } = useSession()
  const comparisons = useQuery(queries.comparisons)
  return (
    <>
      <PageHeader
        title="Compare"
        description="Run two prompts or models on the same pull requests and see what each one finds. Nothing is posted to GitHub."
        actions={canReview && <ButtonLink to="/compare/new" variant="primary">New comparison</ButtonLink>}
      />
      <Loaded query={comparisons}>
        {(items) => (
          <div className="rounded-lg border border-line bg-surface">
            {items.length === 0 && <EmptyState title="No comparisons yet">Try a new prompt or a cheaper model before you switch to it.</EmptyState>}
            <ul className="divide-y divide-line">
              {items.map((c) => (
                <li key={c.id}>
                  <Link to={`/compare/${c.id}`} className="flex items-center gap-4 px-4 py-3 hover:bg-sunken">
                    <span className="min-w-0 flex-1">
                      <span className="block font-medium">{c.a} <span className="font-normal text-muted">and</span> {c.b}</span>
                      <span className="block truncate text-muted">{c.repository}, {plural(c.pullRequests, 'pull request')}, {formatAgo(c.createdAt)}</span>
                    </span>
                    {c.unfinished > 0 && <span className="text-muted">{plural(c.unfinished, 'review')} to go</span>}
                    <ChevronRight className="size-4 text-muted" aria-hidden />
                  </Link>
                </li>
              ))}
            </ul>
          </div>
        )}
      </Loaded>
    </>
  )
}

interface Side {
  promptId: number | null
  providerId: number | null
  model: string
}

export function NewComparisonPage() {
  const navigate = useNavigate()
  const client = useQueryClient()
  const repositories = useQuery(queries.repositories)
  const [repositoryId, setRepositoryId] = useState<number | null>(null)
  const [numbers, setNumbers] = useState<string | null>(null)
  const [a, setA] = useState<Side>({ promptId: null, providerId: null, model: '' })
  const [b, setB] = useState<Side>({ promptId: null, providerId: null, model: '' })
  const [invalid, setInvalid] = useState(false)
  const recent = useQuery({ ...queries.reviews({ repositoryId: String(repositoryId ?? '') }), enabled: repositoryId !== null, placeholderData: undefined })
  // Suggests the latest reviewed pull requests until something is typed.
  const suggested = [...new Set(recent.data?.items.map((r) => r.prNumber))].slice(0, 3).join(', ')
  const start = useMutation({
    mutationFn: (prNumbers: number[]) => api.post<{ id: number }>('/comparisons', { repositoryId, prNumbers, a, b }),
    onSuccess: ({ id }) => {
      void client.invalidateQueries({ queryKey: ['comparisons'] })
      void navigate(`/compare/${id}`)
    },
  })
  const onSubmit = (e: SubmitEvent) => {
    e.preventDefault()
    const parsed = parseNumbers(numbers ?? suggested)
    setInvalid(parsed === null)
    if (parsed) start.mutate(parsed)
  }

  return (
    <form onSubmit={onSubmit}>
      <PageHeader title="New comparison" actions={<Button type="submit" variant="primary" pending={start.isPending}>Start</Button>} />
      <div className="space-y-5">
        <ErrorNote error={invalid ? 'Enter pull request numbers, separated by commas.' : start.error} />
        <Card>
          <div className="grid gap-5 md:grid-cols-2">
            <Field label="Repository">
              <Select required value={repositoryId ?? ''} onChange={(e) => { setRepositoryId(Number(e.target.value)); setNumbers(null) }}>
                <option value="" disabled>Choose one</option>
                {repositories.data?.filter((r) => r.accessible).map((r) => <option key={r.id} value={r.id}>{r.fullName}</option>)}
              </Select>
            </Field>
            <Field label="Pull requests" hint="Up to 10 numbers, open or closed. Each one is reviewed twice, and both count towards spend.">
              <Input required value={numbers ?? suggested} onChange={(e) => setNumbers(e.target.value)} placeholder="12, 15, 18" />
            </Field>
          </div>
        </Card>
        <div className="grid items-start gap-5 md:grid-cols-2">
          <SidePicker title="A" side={a} onChange={setA} />
          <SidePicker title="B" side={b} onChange={setB} />
        </div>
      </div>
    </form>
  )
}

function SidePicker({ title, side, onChange }: { title: string; side: Side; onChange: (side: Side) => void }) {
  const prompts = useQuery(queries.prompts)
  const providers = useQuery(queries.providers)
  const models = useQuery({ ...queries.providerModels(side.providerId ?? 0), enabled: side.providerId !== null })
  const provider = providers.data?.find((p) => p.id === side.providerId)
  return (
    <Card title={title}>
      <div className="space-y-5">
        <Field label="Prompt">
          <Select value={side.promptId ?? ''} onChange={(e) => onChange({ ...side, promptId: e.target.value ? Number(e.target.value) : null })}>
            <option value="">What the repository uses</option>
            {prompts.data?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
          </Select>
        </Field>
        <Field label="AI provider">
          <Select value={side.providerId ?? ''} onChange={(e) => onChange({ ...side, providerId: e.target.value ? Number(e.target.value) : null, model: '' })}>
            <option value="">What the repository uses</option>
            {providers.data?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
          </Select>
        </Field>
        {provider && (
          <fieldset>
            <legend className="mb-1.5 font-medium">Model</legend>
            <ModelPicker name={`model-${title}`} models={models.data} value={side.model} onChange={(model) => onChange({ ...side, model })} placeholder={`${provider.defaultModel} (provider default)`} />
            <div className="mt-2 empty:hidden"><ErrorNote error={models.error} /></div>
          </fieldset>
        )}
      </div>
    </Card>
  )
}
