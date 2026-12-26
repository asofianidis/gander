import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type SubmitEvent, useState } from 'react'
import { ModelPicker } from '../components/ModelPicker'
import { useSession } from '../components/session'
import { Badge, Button, Card, EmptyState, ErrorNote, Field, Input, Loaded, PageHeader, Select } from '../components/ui'
import { api, queries } from '../lib/api'
import type { ModelInfo, Provider, ProviderInput, ProviderKind } from '../lib/types'

const kinds: Record<ProviderKind, string> = { anthropic: 'Anthropic', openAI: 'OpenAI', bedrock: 'AWS Bedrock' }

const regions = [
  'us-east-1', 'us-east-2', 'us-west-2', 'ca-central-1', 'sa-east-1', 'eu-central-1', 'eu-central-2', 'eu-north-1', 'eu-south-1',
  'eu-west-1', 'eu-west-2', 'eu-west-3', 'ap-northeast-1', 'ap-northeast-2', 'ap-northeast-3', 'ap-south-1', 'ap-southeast-1', 'ap-southeast-2',
]

export function ProvidersPage() {
  const { isAdmin } = useSession()
  const client = useQueryClient()
  const providers = useQuery(queries.providers)
  const [editing, setEditing] = useState<Provider | 'new' | null>(null)
  const names = new Map(providers.data?.map((p) => [p.id, p.name]))
  const refresh = () => client.invalidateQueries({ queryKey: ['providers'] })
  const makeDefault = useMutation({ mutationFn: (id: number) => api.post(`/providers/${id}/default`), onSuccess: refresh })
  const remove = useMutation({
    mutationFn: (id: number) => api.delete(`/providers/${id}`),
    onSuccess: () => Promise.all([refresh(), client.invalidateQueries({ queryKey: ['repositories'] })]),
  })

  if (editing)
    return <ProviderForm provider={editing === 'new' ? undefined : editing} others={providers.data?.filter((p) => editing === 'new' || p.id !== editing.id) ?? []} onDone={() => { void refresh(); setEditing(null) }} onCancel={() => setEditing(null)} />

  return (
    <>
      <PageHeader
        title="AI providers"
        description="Code goes straight from this server to the provider you choose."
        actions={isAdmin && <Button variant="primary" onClick={() => setEditing('new')}>Add provider</Button>}
      />
      <div className="mb-4 empty:hidden"><ErrorNote error={makeDefault.error ?? remove.error} /></div>
      <Loaded query={providers}>
        {(items) => (
          <ul className="divide-y divide-line rounded-lg border border-line bg-surface">
            {items.length === 0 && <li><EmptyState title="No providers yet">Add an Anthropic or OpenAI API key, or connect an AWS account with Bedrock access.</EmptyState></li>}
            {items.map((p) => (
              <li key={p.id} className="flex flex-wrap items-center gap-3 px-4 py-3">
                <div className="min-w-0 flex-1">
                  <p className="flex items-center gap-2 font-medium">{p.name}{p.isDefault && <Badge>Default</Badge>}</p>
                  <p className="truncate text-muted">{kinds[p.kind]}{p.region && ` in ${p.region}`}, {p.defaultModel}{p.fallbackProviderId && `, backup is ${names.get(p.fallbackProviderId)}`}</p>
                </div>
                {isAdmin && (
                  <div className="flex gap-1">
                    {!p.isDefault && <Button variant="ghost" onClick={() => makeDefault.mutate(p.id)}>Make default</Button>}
                    <Button variant="ghost" onClick={() => setEditing(p)}>Edit</Button>
                    <Button variant="ghost" className="text-bad" onClick={() => confirm(`Delete "${p.name}"? Repositories using it go back to the default provider.`) && remove.mutate(p.id)}>Delete</Button>
                  </div>
                )}
              </li>
            ))}
          </ul>
        )}
      </Loaded>
    </>
  )
}

function ProviderForm({ provider, others, onDone, onCancel }: { provider?: Provider; others: Provider[]; onDone: () => void; onCancel: () => void }) {
  const [form, setForm] = useState<ProviderInput>({
    id: provider?.id,
    name: provider?.name ?? '',
    kind: provider?.kind ?? 'anthropic',
    defaultModel: provider?.defaultModel ?? '',
    secret: '',
    sessionToken: '',
    awsAccessKeyId: provider?.awsAccessKeyId ?? '',
    region: provider?.region ?? 'us-east-1',
    baseUrl: provider?.baseUrl ?? '',
    effort: provider?.effort ?? '',
    fallbackProviderId: provider?.fallbackProviderId ?? null,
  })
  const [useKeys, setUseKeys] = useState(!!provider?.awsAccessKeyId)
  const payload = { ...form, name: form.name || kinds[form.kind] }

  const models = useMutation({ mutationFn: () => api.post<ModelInfo[]>('/providers/models', payload) })
  const test = useMutation({ mutationFn: () => api.post<{ model: string }>('/providers/test', payload) })
  const save = useMutation({
    mutationFn: () => (provider ? api.put(`/providers/${provider.id}`, payload) : api.post('/providers', payload)),
    onSuccess: onDone,
  })

  const set = (patch: Partial<ProviderInput>) => {
    test.reset()
    // A model list belongs to the account it came from.
    if (Object.keys(patch).some((k) => !['name', 'defaultModel', 'effort', 'fallbackProviderId'].includes(k))) models.reset()
    setForm((f) => ({ ...f, ...patch }))
  }
  const onSubmit = (e: SubmitEvent) => {
    e.preventDefault()
    save.mutate()
  }
  const secretHint = provider?.hasSecret ? 'Leave blank to keep the saved one.' : undefined

  return (
    <form onSubmit={onSubmit} autoComplete="off">
      <PageHeader title={provider ? `Edit ${provider.name}` : 'Add a provider'} />
      <div className="max-w-2xl space-y-5">
        <Card title="Connection">
          <div className="space-y-5">
            {!provider && (
              <fieldset>
                <legend className="mb-1.5 font-medium">Service</legend>
                <div className="grid gap-2 sm:grid-cols-3">
                  {(Object.keys(kinds) as ProviderKind[]).map((kind) => (
                    <label key={kind} className="flex cursor-pointer items-center gap-2.5 rounded-md border border-line-strong px-3 py-2.5 has-checked:border-ink has-checked:bg-sunken">
                      <input type="radio" name="kind" className="accent-ink" checked={form.kind === kind} onChange={() => set({ kind, defaultModel: '', secret: '', baseUrl: '' })} />
                      <span className="font-medium">{kinds[kind]}</span>
                    </label>
                  ))}
                </div>
              </fieldset>
            )}
            <Field label="Name"><Input value={form.name} placeholder={kinds[form.kind]} onChange={(e) => set({ name: e.target.value })} /></Field>

            {form.kind === 'bedrock' ? (
              <>
                <Field label="Region">
                  <Select value={form.region} onChange={(e) => set({ region: e.target.value })}>
                    {[...new Set([form.region, ...regions])].map((r) => <option key={r}>{r}</option>)}
                  </Select>
                </Field>
                <Field label="Credentials">
                  <Select value={useKeys ? 'keys' : 'chain'} onChange={(e) => { setUseKeys(e.target.value === 'keys'); set({ awsAccessKeyId: '', secret: '', sessionToken: '' }) }}>
                    <option value="chain">From the server: IAM role, environment or AWS profile</option>
                    <option value="keys">Access key</option>
                  </Select>
                </Field>
                {useKeys && (
                  <>
                    <Field label="Access key ID"><Input required value={form.awsAccessKeyId} onChange={(e) => set({ awsAccessKeyId: e.target.value })} /></Field>
                    <Field label="Secret access key" hint={secretHint}>
                      <Input type="password" autoComplete="new-password" required={!provider?.hasSecret} value={form.secret} onChange={(e) => set({ secret: e.target.value })} />
                    </Field>
                    <Field label="Session token" hint="Only for temporary credentials.">
                      <Input type="password" autoComplete="new-password" value={form.sessionToken} onChange={(e) => set({ sessionToken: e.target.value })} />
                    </Field>
                  </>
                )}
              </>
            ) : (
              <>
                <Field label="API key" hint={secretHint}>
                  <Input type="password" autoComplete="new-password" required={!provider?.hasSecret && !form.baseUrl} value={form.secret} onChange={(e) => set({ secret: e.target.value })} />
                </Field>
                <Field label="Base URL" hint={form.kind === 'openAI' ? 'Optional. Point this at any OpenAI-compatible server, such as Ollama or vLLM.' : 'Optional. For a gateway that speaks the Anthropic API.'}>
                  <Input type="url" value={form.baseUrl} placeholder={form.kind === 'openAI' ? 'https://api.openai.com/v1' : 'https://api.anthropic.com'} onChange={(e) => set({ baseUrl: e.target.value })} />
                </Field>
              </>
            )}
          </div>
        </Card>

        <Card title="Default model" actions={<Button pending={models.isPending} onClick={() => models.mutate()}>{form.kind === 'bedrock' ? 'Load model catalog' : 'Load models'}</Button>}>
          <div className="space-y-5">
            <ErrorNote error={models.error} />
            <ModelPicker models={models.data} value={form.defaultModel} onChange={(defaultModel) => set({ defaultModel })} />
            <Field label="Reasoning effort" hint="Higher effort finds more and costs more. Older models do not support this.">
              <Select value={form.effort} onChange={(e) => set({ effort: e.target.value })}>
                <option value="">Model default</option>
                <option value="low">Low</option>
                <option value="medium">Medium</option>
                <option value="high">High</option>
                <option value="xhigh">Extra high</option>
                <option value="max">Max</option>
              </Select>
            </Field>
          </div>
        </Card>

        {others.length > 0 && (
          <Card title="Backup">
            <Field label="If this provider fails, use" hint="With its default model, for reviews and replies. Your code then goes to that provider too.">
              <Select value={form.fallbackProviderId ?? ''} onChange={(e) => set({ fallbackProviderId: e.target.value ? Number(e.target.value) : null })}>
                <option value="">Nothing, try this one again later</option>
                {others.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
              </Select>
            </Field>
          </Card>
        )}

        <ErrorNote error={save.error ?? test.error} />
        <div className="flex flex-wrap items-center gap-2">
          <Button type="submit" variant="primary" pending={save.isPending}>{provider ? 'Save changes' : 'Add provider'}</Button>
          <Button pending={test.isPending} disabled={!form.defaultModel} onClick={() => test.mutate()}>Test connection</Button>
          <Button variant="ghost" onClick={onCancel}>Cancel</Button>
          {test.data && <span role="status" className="text-good">{test.data.model} replied.</span>}
        </div>
      </div>
    </form>
  )
}
