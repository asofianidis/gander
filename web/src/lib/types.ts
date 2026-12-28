export type Role = 'admin' | 'member'
export type ProviderKind = 'anthropic' | 'openAI' | 'bedrock'
export const severities = ['critical', 'major', 'minor', 'nit'] as const
export type Severity = (typeof severities)[number]
export type Risk = 'low' | 'medium' | 'high'
export type ReviewStatus = 'queued' | 'running' | 'completed' | 'failed' | 'superseded' | 'cancelled' | 'skipped'
export type ReviewTrigger = 'opened' | 'push' | 'command' | 'manual'

export type FindingState = 'open' | 'fixed' | 'dismissed'
export type SkipReason = 'ignored' | 'noText' | 'tooLarge' | 'overLimit' | 'failed' | 'budget'

export interface User {
  id: number
  email: string
  name: string
  role: Role
  createdAt: string
  /** Always true for admins. */
  canReview: boolean
  /** Null means every repository. */
  repositoryIds: number[] | null
}

export interface AuthStatus {
  needsSetup: boolean
  setupTokenRequired: boolean
  /** What to call the sign-in provider, or null when there is none. */
  singleSignOn: string | null
  /** False when people can only sign in through the provider. */
  passwords: boolean
  user: User | null
}

export interface GitHubStatus {
  apps: GitHubApp[]
}

export interface GitHubApp {
  id: number
  /** GitHub's own number for the app. */
  appId: number
  name: string
  slug: string
  ownerLogin: string
  htmlUrl: string
  webhookActive: boolean
  createdAt: string
  installUrl: string
  installations: {
    id: number
    accountLogin: string
    accountType: string
    avatarUrl: string | null
    suspended: boolean
    /** One permission or event per line, or empty. */
    missingAccess: string
    repositoryCount: number
  }[]
}

export interface RepositorySettings {
  enabled: boolean
  promptId: number | null
  providerId: number | null
  model: string | null
  reviewOnPush: boolean
  reviewDrafts: boolean
  reviewBots: boolean
  collaboratorsOnly: boolean
  includeFileContext: boolean
  includeGuidelines: boolean
  includeRelatedCode: boolean
  minSeverity: Severity
  maxComments: number
  ignorePaths: string
  blockOn: Severity | null
  replyToComments: boolean
  learnFromFeedback: boolean
  doubleCheck: boolean
  monthlyBudgetUsd: number | null
}

export interface Repository {
  id: number
  fullName: string
  private: boolean
  defaultBranch: string
  accessible: boolean
  accountLogin: string | null
  reviewCount: number
  lastReviewAt: string | null
  settings: RepositorySettings
}

export interface Provider {
  id: number
  name: string
  kind: ProviderKind
  isDefault: boolean
  defaultModel: string
  hasSecret: boolean
  awsAccessKeyId: string | null
  region: string | null
  baseUrl: string | null
  effort: string | null
  fallbackProviderId: number | null
}

export interface ProviderInput {
  id?: number
  name: string
  kind: ProviderKind
  defaultModel: string
  secret: string
  sessionToken: string
  awsAccessKeyId: string
  region: string
  baseUrl: string
  effort: string
  fallbackProviderId: number | null
}

export interface ModelInfo {
  id: string
  name: string
  group: string
}

export interface ModelPrice {
  model: string
  inputPerMillion: number
  outputPerMillion: number
}

export interface Prompt {
  id: number
  name: string
  description: string
  isDefault: boolean
  version: number
  content: string
  updatedAt: string
  repositoryCount: number
}

export interface PromptVersion {
  version: number
  content: string
  createdAt: string
}

export interface ReviewItem {
  id: number
  repositoryId: number
  repository: string
  prNumber: number
  prTitle: string
  prAuthor: string
  prUrl: string
  headSha: string
  trigger: ReviewTrigger
  status: ReviewStatus
  dryRun: boolean
  risk: Risk | null
  model: string | null
  costUsd: number | null
  queuedAt: string
  startedAt: string | null
  completedAt: string | null
  findings: Record<Severity, number>
}

export interface Finding {
  id: number
  path: string
  startLine: number | null
  line: number | null
  severity: Severity
  category: string
  title: string
  body: string
  suggestion: string | null
  commentUrl: string | null
  thumbsUp: number
  thumbsDown: number
  state: FindingState
  fixedInSha: string | null
  /** Why the last reply on GitHub got no answer. */
  replyError: string | null
}

export interface ReviewDetail {
  review: ReviewItem
  summary: string | null
  error: string | null
  warning: string | null
  additions: number
  deletions: number
  filesReviewed: number
  filesSkipped: number
  skippedFiles: { reason: SkipReason; path: string }[]
  promptId: number | null
  promptName: string | null
  promptVersion: number | null
  providerKind: ProviderKind | null
  inputTokens: number
  outputTokens: number
  attempts: number
  nextAttemptAt: string | null
  textRemovedAt: string | null
  /** Who asked for it, here or on GitHub. */
  requestedBy: string | null
  droppedFindings: string[]
  fallbackReason: string | null
  paused: boolean
  findings: Finding[]
  /** Still open from earlier reviews of the same pull request. */
  earlierFindings: Finding[]
  otherReviews: ReviewItem[]
}

export interface Settings {
  publicUrl: string | null
  pollingEnabled: boolean
  pollIntervalMinutes: number
  monthlyBudgetUsd: number | null
  retentionDays: number | null
  spentThisMonthUsd: number
}

export interface AlertSettings {
  service: 'slack' | 'teams' | null
  onCritical: boolean
  onFailure: boolean
  onBudget: boolean
  error: string | null
}

export interface Totals {
  reviews: number
  pullRequests: number
  findings: number
  failed: number
  averageSeconds: number | null
  costUsd: number
  unpricedReviews: number
  inputTokens: number
  outputTokens: number
  thumbsUp: number
  thumbsDown: number
  fixed: number
}

export type DayPoint = { date: string; reviews: number; costUsd: number } & Record<Severity, number>

export interface Analytics {
  current: Totals
  previous: Totals
  daily: DayPoint[]
  categories: { category: string; count: number }[]
  risk: Record<Risk, number>
  mergedWithFindings: { reviewId: number; repository: string; prNumber: number; title: string; mergedAt: string; critical: number; major: number }[]
  repositories: { id: number; name: string; reviews: number; pullRequests: number; findings: number; costUsd: number | null }[]
  models: {
    model: string
    reviews: number
    findingsPerReview: number
    averageSeconds: number | null
    costUsd: number | null
    thumbsUp: number
    thumbsDown: number
    findings: number
    fixed: number
  }[]
  prompts: {
    promptId: number | null
    name: string
    version: number | null
    reviews: number
    findingsPerReview: number
    thumbsUp: number
    thumbsDown: number
    findings: number
    fixed: number
  }[]
}

export interface ComparisonItem {
  id: number
  repository: string
  createdAt: string
  pullRequests: number
  unfinished: number
  a: string
  b: string
}

export interface ComparedReview {
  id: number
  status: ReviewStatus
  error: string | null
  risk: Risk | null
  costUsd: number | null
  seconds: number | null
  inputTokens: number
  outputTokens: number
  /** Shared means the other side raised the same problem. */
  findings: (Pick<Finding, 'path' | 'line' | 'severity' | 'category' | 'title' | 'body'> & { shared: boolean })[]
}

export interface ComparisonDetail {
  id: number
  repository: string
  createdAt: string
  a: { prompt: string | null; promptVersion: number | null; model: string }
  b: { prompt: string | null; promptVersion: number | null; model: string }
  pulls: { prNumber: number; prTitle: string; prUrl: string; a: ComparedReview; b: ComparedReview }[]
}

export interface AuditPage {
  total: number
  pageSize: number
  items: { id: number; at: string; who: string; what: string }[]
}
