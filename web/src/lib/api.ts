import { QueryClient, keepPreviousData, queryOptions } from '@tanstack/react-query'
import { isUnfinished } from './compare'
import type {
  AlertSettings, Analytics, AuditPage, AuthStatus, ComparisonDetail, ComparisonItem, GitHubStatus, ModelInfo, ModelPrice, Prompt, PromptVersion, Provider,
  Repository, RepositorySettings, ReviewDetail, ReviewItem, Settings, User,
} from './types'

export class ApiError extends Error {
  status: number
  constructor(message: string, status: number) {
    super(message)
    this.status = status
  }
}

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const response = await fetch(`/api${path}`, {
    method,
    headers: body === undefined ? undefined : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  if (!response.ok) {
    const problem = await response.json().catch(() => null)
    const fallback = response.status === 429 ? 'Too many attempts. Wait a minute and try again.' : `The server returned an error (${response.status}).`
    // The session ended, so send the app back to the sign-in page.
    if (response.status === 401 && !path.startsWith('/auth/')) void queryClient.invalidateQueries({ queryKey: ['auth'] })
    throw new ApiError(problem?.detail ?? fallback, response.status)
  }
  const text = await response.text()
  return (text ? JSON.parse(text) : undefined) as T
}

export const api = {
  get: <T>(path: string) => request<T>('GET', path),
  post: <T = void>(path: string, body?: unknown) => request<T>('POST', path, body),
  put: <T = void>(path: string, body: unknown) => request<T>('PUT', path, body),
  delete: (path: string) => request<void>('DELETE', path),
}

export const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      staleTime: 15_000,
      retry: (count, error) => !(error instanceof ApiError && error.status < 500) && count < 2,
    },
  },
})

export interface ReviewFilters {
  owner?: string
  repositoryId?: string
  status?: string
  risk?: string
  search?: string
  page?: string
}

function toQuery(params: object) {
  const entries = Object.entries(params).filter(([, v]) => v !== undefined && v !== '')
  return entries.length ? `?${new URLSearchParams(entries.map(([k, v]) => [k, String(v)]))}` : ''
}

const isActive = (r: ReviewItem) => r.status === 'queued' || r.status === 'running'

export const queries = {
  auth: queryOptions({ queryKey: ['auth'], queryFn: () => api.get<AuthStatus>('/auth/status') }),
  users: queryOptions({ queryKey: ['users'], queryFn: () => api.get<User[]>('/users') }),
  github: queryOptions({ queryKey: ['github'], queryFn: () => api.get<GitHubStatus>('/github') }),
  repositories: queryOptions({ queryKey: ['repositories'], queryFn: () => api.get<Repository[]>('/repositories') }),
  repositoryDefaults: queryOptions({ queryKey: ['repository-defaults'], queryFn: () => api.get<RepositorySettings>('/repository-defaults') }),
  repository: (id: number) =>
    queryOptions({ queryKey: ['repositories', id], queryFn: () => api.get<Repository>(`/repositories/${id}`) }),
  providers: queryOptions({ queryKey: ['providers'], queryFn: () => api.get<Provider[]>('/providers') }),
  providerModels: (id: number) =>
    queryOptions({
      queryKey: ['providers', id, 'models'],
      queryFn: () => api.get<ModelInfo[]>(`/providers/${id}/models`),
      staleTime: 10 * 60_000,
    }),
  prices: queryOptions({ queryKey: ['prices'], queryFn: () => api.get<ModelPrice[]>('/model-prices') }),
  prompts: queryOptions({ queryKey: ['prompts'], queryFn: () => api.get<Prompt[]>('/prompts') }),
  prompt: (id: number) => queryOptions({ queryKey: ['prompts', id], queryFn: () => api.get<Prompt>(`/prompts/${id}`) }),
  promptVersions: (id: number) =>
    queryOptions({ queryKey: ['prompts', id, 'versions'], queryFn: () => api.get<PromptVersion[]>(`/prompts/${id}/versions`) }),
  outputRules: queryOptions({
    queryKey: ['output-rules'],
    queryFn: () => api.get<{ text: string }>('/prompts/output-rules'),
    staleTime: Infinity,
  }),
  reviews: (filters: ReviewFilters) =>
    queryOptions({
      queryKey: ['reviews', filters],
      queryFn: () => api.get<{ total: number; pageSize: number; items: ReviewItem[] }>(`/reviews${toQuery(filters)}`),
      placeholderData: keepPreviousData,
      refetchInterval: (query) => (query.state.data?.items.some(isActive) ? 3000 : 30_000),
    }),
  review: (id: number) =>
    queryOptions({
      queryKey: ['reviews', id],
      queryFn: () => api.get<ReviewDetail>(`/reviews/${id}`),
      refetchInterval: (query) => (query.state.data && isActive(query.state.data.review) ? 2000 : false),
    }),
  analytics: (filters: { days: string; owner?: string; repositoryId?: string }) =>
    queryOptions({
      queryKey: ['analytics', filters],
      queryFn: () => api.get<Analytics>(`/analytics${toQuery(filters)}`),
      placeholderData: keepPreviousData,
    }),
  comparisons: queryOptions({
    queryKey: ['comparisons'],
    queryFn: () => api.get<ComparisonItem[]>('/comparisons'),
    refetchInterval: (query) => (query.state.data?.some((c) => c.unfinished > 0) ? 5000 : false),
  }),
  comparison: (id: number) =>
    queryOptions({
      queryKey: ['comparisons', id],
      queryFn: () => api.get<ComparisonDetail>(`/comparisons/${id}`),
      refetchInterval: (query) => (query.state.data?.pulls.some((p) => isUnfinished(p.a) || isUnfinished(p.b)) ? 3000 : false),
    }),
  alerts: queryOptions({ queryKey: ['alerts'], queryFn: () => api.get<AlertSettings>('/alerts') }),
  audit: (page: number) => queryOptions({ queryKey: ['audit', page], queryFn: () => api.get<AuditPage>(`/audit?page=${page}`), placeholderData: keepPreviousData }),
  settings: queryOptions({ queryKey: ['settings'], queryFn: () => api.get<Settings>('/settings') }),
}
