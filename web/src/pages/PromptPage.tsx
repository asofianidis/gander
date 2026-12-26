import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type SubmitEvent, useState } from 'react'
import { useNavigate, useParams } from 'react-router'
import { useSession } from '../components/session'
import { Badge, Button, Card, ErrorNote, Field, Input, Loaded, PageHeader, Textarea } from '../components/ui'
import { api, queries } from '../lib/api'
import { formatAgo } from '../lib/format'
import type { Prompt } from '../lib/types'
import { StartReviewDialog } from './ReviewsPage'

export function NewPromptPage() {
  return <Editor />
}

export function PromptPage() {
  const id = Number(useParams().id)
  const query = useQuery(queries.prompt(id))
  return <Loaded query={query}>{(prompt) => <Editor key={prompt.id} prompt={prompt} />}</Loaded>
}

function Editor({ prompt }: { prompt?: Prompt }) {
  const { isAdmin } = useSession()
  const client = useQueryClient()
  const navigate = useNavigate()
  const [form, setForm] = useState({ name: prompt?.name ?? '', description: prompt?.description ?? '', content: prompt?.content ?? '' })
  const [trying, setTrying] = useState(false)
  const rules = useQuery(queries.outputRules)
  const refresh = () => client.invalidateQueries({ queryKey: ['prompts'] })

  const save = useMutation({
    mutationFn: () => (prompt ? api.put<Prompt>(`/prompts/${prompt.id}`, form) : api.post<Prompt>('/prompts', form)),
    onSuccess: async (saved) => {
      await refresh()
      if (!prompt) void navigate(`/prompts/${saved.id}`, { replace: true })
    },
  })
  const makeDefault = useMutation({ mutationFn: () => api.post(`/prompts/${prompt!.id}/default`), onSuccess: refresh })
  const remove = useMutation({
    mutationFn: () => api.delete(`/prompts/${prompt!.id}`),
    onSuccess: async () => {
      await navigate('/prompts')
      await refresh()
    },
  })

  const set = (patch: Partial<typeof form>) => {
    save.reset()
    setForm((f) => ({ ...f, ...patch }))
  }
  const changed = !prompt || form.name !== prompt.name || form.description !== prompt.description || form.content !== prompt.content
  const onSubmit = (e: SubmitEvent) => {
    e.preventDefault()
    save.mutate()
  }

  return (
    <>
      <form onSubmit={onSubmit}>
        <PageHeader
          title={prompt?.name ?? 'New prompt'}
          description={prompt && <span className="flex items-center gap-2">Version {prompt.version}, edited {formatAgo(prompt.updatedAt)}{prompt.isDefault && <Badge>Default</Badge>}</span>}
          actions={
            isAdmin && (
              <>
                {prompt && <Button disabled={changed} title={changed ? 'Save your changes first' : undefined} onClick={() => setTrying(true)}>Try on a pull request</Button>}
                <Button type="submit" variant="primary" pending={save.isPending} disabled={!changed}>{prompt ? (changed ? 'Save changes' : 'Saved') : 'Create prompt'}</Button>
              </>
            )
          }
        />
        <div className="mb-4 empty:hidden"><ErrorNote error={save.error ?? makeDefault.error ?? remove.error} /></div>
        <fieldset disabled={!isAdmin} className="space-y-5">
          <Card>
            <div className="grid gap-5 md:grid-cols-2">
              <Field label="Name"><Input required value={form.name} onChange={(e) => set({ name: e.target.value })} /></Field>
              <Field label="Description"><Input value={form.description} onChange={(e) => set({ description: e.target.value })} /></Field>
            </div>
            <div className="mt-5">
              <Field label="Instructions" hint="Describe what matters to your team: the risks you care about, the conventions to enforce, the tone to use.">
                <Textarea required rows={18} maxLength={50_000} value={form.content} onChange={(e) => set({ content: e.target.value })} />
              </Field>
            </div>
            <details className="mt-4">
              <summary className="text-muted hover:text-ink">Added after your instructions</summary>
              <pre className="mt-3 max-h-80 overflow-auto rounded-md bg-sunken p-4 font-mono text-xs leading-relaxed whitespace-pre-wrap">{rules.data?.text}</pre>
            </details>
          </Card>
        </fieldset>
      </form>
      {prompt && <History prompt={prompt} onRestore={isAdmin ? (content) => { set({ content }); window.scrollTo({ top: 0 }) } : undefined} />}
      {prompt && isAdmin && !prompt.isDefault && (
        <div className="mt-5 flex gap-2">
          <Button pending={makeDefault.isPending} onClick={() => makeDefault.mutate()}>Make default</Button>
          <Button variant="danger" pending={remove.isPending} onClick={() => confirm(`Delete "${prompt.name}"? Repositories using it go back to the default prompt.`) && remove.mutate()}>Delete prompt</Button>
        </div>
      )}
      {trying && prompt && <StartReviewDialog promptId={prompt.id} onClose={() => setTrying(false)} />}
    </>
  )
}

function History({ prompt, onRestore }: { prompt: Prompt; onRestore?: (content: string) => void }) {
  const versions = useQuery(queries.promptVersions(prompt.id))
  const older = versions.data?.filter((v) => v.version !== prompt.version) ?? []
  if (older.length === 0) return null
  return (
    <Card title="Earlier versions" className="mt-5">
      <ul className="divide-y divide-line">
        {older.map((v) => (
          <li key={v.version} className="py-2">
            <details>
              <summary>Version {v.version}<span className="text-muted">, {formatAgo(v.createdAt)}</span></summary>
              <pre className="mt-2 max-h-80 overflow-auto rounded-md bg-sunken p-4 font-mono text-xs leading-relaxed whitespace-pre-wrap">{v.content}</pre>
              {onRestore && <Button className="mt-2" onClick={() => onRestore(v.content)}>Copy into editor</Button>}
            </details>
          </li>
        ))}
      </ul>
    </Card>
  )
}
