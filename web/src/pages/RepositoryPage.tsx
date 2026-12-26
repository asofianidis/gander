import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import type { ReactNode, SubmitEvent } from 'react'
import { useState } from 'react'
import { useParams } from 'react-router'
import { ModelPicker } from '../components/ModelPicker'
import { useSession } from '../components/session'
import { Button, ButtonLink, Card, ErrorNote, Field, Input, Loaded, PageHeader, Select, Textarea, Toggle } from '../components/ui'
import { api, queries } from '../lib/api'
import type { Repository, RepositorySettings, Severity } from '../lib/types'

export function RepositoryPage() {
  const id = Number(useParams().id)
  const query = useQuery(queries.repository(id))
  return (
    <Loaded query={query}>
      {(repo) => (
        <SettingsForm
          key={repo.id}
          title={repo.fullName}
          settings={repo.settings}
          isPrivate={repo.private}
          actions={<ButtonLink to={`/reviews?repository=${repo.id}`}>View reviews</ButtonLink>}
          notice={!repo.accessible && <ErrorNote error="The GitHub App can no longer see this repository, so it is not being reviewed." />}
          onSave={async (form) => (await api.put<Repository>(`/repositories/${repo.id}`, form)).settings}
        />
      )}
    </Loaded>
  )
}

/** What repositories start out with when the GitHub App first sees them. */
export function RepositoryDefaultsPage() {
  const query = useQuery(queries.repositoryDefaults)
  return (
    <Loaded query={query}>
      {(settings) => (
        <SettingsForm
          title="Settings for new repositories"
          description="Used when the GitHub App first sees a repository. Public ones always start with Collaborators only turned on. Existing repositories do not change, unless you select them on the Repositories page and apply these."
          settings={settings}
          isPrivate
          onSave={(form) => api.put<RepositorySettings>('/repository-defaults', form)}
        />
      )}
    </Loaded>
  )
}

function SettingsForm({ title, description, settings, isPrivate, actions, notice, onSave }: {
  title: string
  description?: string
  settings: RepositorySettings
  isPrivate: boolean
  actions?: ReactNode
  notice?: ReactNode
  onSave: (settings: RepositorySettings) => Promise<RepositorySettings>
}) {
  const { isAdmin } = useSession()
  const client = useQueryClient()
  const [form, setForm] = useState(settings)
  const prompts = useQuery(queries.prompts)
  const providers = useQuery(queries.providers)
  const models = useQuery({ ...queries.providerModels(form.providerId ?? 0), enabled: form.providerId !== null })
  const provider = providers.data?.find((p) => p.id === form.providerId)
  const defaultProvider = providers.data?.find((p) => p.isDefault)
  const defaultPrompt = prompts.data?.find((p) => p.isDefault)

  const save = useMutation({
    mutationFn: () => onSave(form),
    onSuccess: (saved) => {
      setForm(saved)
      return Promise.all([client.invalidateQueries({ queryKey: ['repositories'] }), client.invalidateQueries({ queryKey: ['repository-defaults'] })])
    },
  })
  const set = <K extends keyof RepositorySettings>(key: K, value: RepositorySettings[K]) => {
    save.reset()
    setForm((f) => ({ ...f, [key]: value }))
  }
  const onSubmit = (e: SubmitEvent) => {
    e.preventDefault()
    save.mutate()
  }

  return (
    <form onSubmit={onSubmit}>
      <PageHeader
        title={title}
        description={description}
        actions={
          <>
            {actions}
            {isAdmin && <Button type="submit" variant="primary" pending={save.isPending}>{save.isSuccess ? 'Saved' : 'Save changes'}</Button>}
          </>
        }
      />
      <fieldset disabled={!isAdmin} className="space-y-5">
        <ErrorNote error={save.error} />
        {notice}
        <Card title="When to review">
          <div className="space-y-4">
            <Toggle label="Review new pull requests" checked={form.enabled} onChange={(v) => set('enabled', v)} disabled={!isAdmin} />
            <Toggle label="Review again on new commits" hint="Only files that changed since the last review are sent, and problems already reported are not repeated." checked={form.reviewOnPush} onChange={(v) => set('reviewOnPush', v)} disabled={!isAdmin} />
            <Toggle label="Include drafts" checked={form.reviewDrafts} onChange={(v) => set('reviewDrafts', v)} disabled={!isAdmin} />
            <Toggle label="Include bots" hint="Such as Dependabot and Renovate." checked={form.reviewBots} onChange={(v) => set('reviewBots', v)} disabled={!isAdmin} />
            <Toggle label="Answer replies" hint="When a collaborator replies to a finding, answer them, and withdraw the finding if they are right. Needs a public address." checked={form.replyToComments} onChange={(v) => set('replyToComments', v)} disabled={!isAdmin} />
            <Toggle
              label="Collaborators only"
              hint={isPrivate ? 'Skip pull requests from people without access to the repository.' : 'Anyone can open a pull request on a public repository, and each review costs tokens. Turn this on to skip outsiders.'}
              checked={form.collaboratorsOnly}
              onChange={(v) => set('collaboratorsOnly', v)}
              disabled={!isAdmin}
            />
            <Field label="Monthly budget in US dollars" hint="Reviews of this repository stop for the month at this amount. Leave empty for no limit beyond the one in Settings.">
              <Input type="number" min={0.01} step="any" className="!w-28" value={form.monthlyBudgetUsd ?? ''} onChange={(e) => set('monthlyBudgetUsd', e.target.value === '' ? null : Number(e.target.value))} />
            </Field>
          </div>
        </Card>

        <Card title="Prompt and model">
          <div className="grid gap-5 md:grid-cols-2">
            <Field label="Prompt">
              <Select value={form.promptId ?? ''} onChange={(e) => set('promptId', e.target.value ? Number(e.target.value) : null)}>
                <option value="">Default{defaultPrompt && ` (${defaultPrompt.name})`}</option>
                {prompts.data?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
              </Select>
            </Field>
            <Field label="AI provider">
              <Select value={form.providerId ?? ''} onChange={(e) => setForm({ ...form, providerId: e.target.value ? Number(e.target.value) : null, model: null })}>
                <option value="">Default{defaultProvider && ` (${defaultProvider.name})`}</option>
                {providers.data?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
              </Select>
            </Field>
          </div>
          {provider && (
            <div className="mt-5">
              <p className="mb-1.5 font-medium">Model</p>
              <ModelPicker models={models.data} value={form.model ?? ''} onChange={(m) => set('model', m || null)} disabled={!isAdmin} placeholder={`${provider.defaultModel} (provider default)`} />
              <div className="mt-2 empty:hidden"><ErrorNote error={models.error} /></div>
            </div>
          )}
        </Card>

        <Card title="What to report" description={<>A <a className="text-link hover:underline" href="https://github.com/asofianidis/gander/blob/main/docs/repositories.md#settings-in-the-repository" target="_blank" rel="noreferrer">.gander.yml file</a> in the repository can override some of this.</>}>
          <div className="grid gap-5 md:grid-cols-2">
            <Field label="Lowest severity to report">
              <Select value={form.minSeverity} onChange={(e) => set('minSeverity', e.target.value as Severity)}>
                <option value="nit">Nit: everything, including polish</option>
                <option value="minor">Minor: real but limited problems</option>
                <option value="major">Major: bugs users will hit</option>
                <option value="critical">Critical: outages and security holes</option>
              </Select>
            </Field>
            <Field label="Most comments per review" hint="The most severe findings are kept.">
              <Input type="number" min={1} max={100} required value={form.maxComments} onChange={(e) => set('maxComments', e.target.valueAsNumber)} />
            </Field>
            <Field label="Fail the check on GitHub" hint="While a finding this severe is open, or if the review could not run. To stop merging, make the Gander check required in the repository's branch rules on GitHub.">
              <Select value={form.blockOn ?? ''} onChange={(e) => set('blockOn', (e.target.value || null) as Severity | null)}>
                <option value="">Never</option>
                <option value="critical">Critical findings</option>
                <option value="major">Major findings and up</option>
                <option value="minor">Minor findings and up</option>
              </Select>
            </Field>
            <Field label="Ignored paths" hint="One pattern per line, like a .gitignore. Lock files, minified files, dist, vendor and node_modules are always ignored.">
              <Textarea rows={5} value={form.ignorePaths} onChange={(e) => set('ignorePaths', e.target.value)} placeholder={'*.generated.ts\ndocs/'} />
            </Field>
            <div className="space-y-4 md:pt-7">
              <Toggle label="Send whole files" hint="Give the model each changed file in full, along with the diff. This finds more problems and uses more tokens." checked={form.includeFileContext} onChange={(v) => set('includeFileContext', v)} disabled={!isAdmin} />
              <Toggle label="Send code that uses what changed" hint="Search the rest of the repository for the names a pull request changes, so callers it breaks can be found." checked={form.includeRelatedCode} onChange={(v) => set('includeRelatedCode', v)} disabled={!isAdmin} />
              <Toggle label="Double-check serious findings" hint="Have the model try to disprove major and critical findings before posting them. Fewer false alarms, for about one more request per review." checked={form.doubleCheck} onChange={(v) => set('doubleCheck', v)} disabled={!isAdmin} />
              <Toggle label="Learn from feedback" hint={`Tell the model which findings were dismissed${isPrivate ? ' or voted down' : ''} here, so it leaves out similar ones.`} checked={form.learnFromFeedback} onChange={(v) => set('learnFromFeedback', v)} disabled={!isAdmin} />
              <Toggle label="Follow the repository's guidelines" hint="Add AGENTS.md, or CLAUDE.md if there is none, to the prompt." checked={form.includeGuidelines} onChange={(v) => set('includeGuidelines', v)} disabled={!isAdmin} />
            </div>
          </div>
        </Card>
      </fieldset>
    </form>
  )
}
