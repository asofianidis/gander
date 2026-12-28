// Made-up data for the screenshots. Nothing in here belongs to a real organization or person.
import { DatabaseSync } from 'node:sqlite'

const minute = 60_000, hour = 60 * minute, day = 24 * hour

/** Fills a fresh database, in which the first admin account and the AI providers already exist. */
export function fill(path) {
  const db = new DatabaseSync(path)
  const now = Date.now()
  const at = (ago) => new Date(now - ago).toISOString().replace('T', ' ').replace('Z', '')

  /** Columns that are not given get their default, or a zero or empty text. */
  const insert = (table, row) => {
    const values = { ...row }
    for (const c of db.prepare(`pragma table_info("${table}")`).all())
      if (!(c.name in values) && c.notnull && c.dflt_value === null && c.name !== 'Id') values[c.name] = c.type === 'TEXT' ? '' : 0
    const names = Object.keys(values)
    const result = db.prepare(`insert into "${table}" (${names.map((n) => `"${n}"`).join(', ')}) values (${names.map(() => '?').join(', ')})`).run(...Object.values(values))
    return Number(result.lastInsertRowid)
  }

  // The same numbers every time, so new screenshots only differ where the app does.
  let seed = 7
  const random = () => (seed = (seed * 48271) % 2147483647) / 2147483647
  const between = (a, b) => Math.floor(a + random() * (b - a + 1))
  const pick = (list) => list[between(0, list.length - 1)]

  db.exec('begin')
  const [anthropic, bedrock] = db.prepare('select Id from Providers order by Id').all().map((p) => p.Id)

  const app = insert('GitHubApps', { AppId: 1, Slug: 'gander-4f2a1c', Name: 'Gander 4f2a1c', OwnerLogin: 'acme', HtmlUrl: 'https://github.com/apps/gander-4f2a1c', EncryptedPrivateKey: 'none', WebhookActive: 1, CreatedAt: at(80 * day) })
  const installation = insert('Installations', { GitHubAppId: app, GitHubId: 1, AccountLogin: 'acme', AccountType: 'Organization' })

  const prompt = (name, description, versions, ago) => {
    const id = insert('Prompts', { Name: name, Description: description, CurrentVersion: versions.length, CreatedAt: at(ago + 30 * day), UpdatedAt: at(ago) })
    versions.forEach((content, i) => insert('PromptVersions', { PromptId: id, Version: i + 1, Content: content, CreatedAt: at(ago + (versions.length - 1 - i) * 9 * day) }))
    return id
  }
  const general = db.prepare('select Id from Prompts').get().Id
  db.prepare('update Prompts set CreatedAt = ?, UpdatedAt = ?').run(at(80 * day), at(80 * day))
  const security = prompt('Payments and security', 'For services that handle money or personal data.', [
    'Review this change as a security engineer.\n\nLook for missing authorization, injection and leaked secrets.',
    'Review this change as a security engineer who knows payment systems.\n\nLook for missing authorization, injection, leaked secrets and rounding errors.',
    `Review this change as a security engineer who knows payment systems.

Look for:
- Endpoints that do not check who is asking, or for which account
- Injection, unsafe deserialization and secrets in code or logs
- Money kept in floating point, or rounded more than once
- Payments that run twice when a request is retried
- Personal data in logs, URLs or error messages

Say how an attacker or a retry would trigger the problem. Leave out style.`,
  ], 6 * day)
  prompt('Short and strict', 'Only problems that should stop a merge.', ['Report only bugs, security holes and data loss that should stop this change from being merged. At most five, one or two sentences each.'], 21 * day)

  let gitHubId = 100
  const repo = (name, settings = {}) => insert('Repositories', {
    GitHubId: ++gitHubId, InstallationId: installation, FullName: `acme/${name}`, Private: 1, DefaultBranch: 'main', Enabled: 1, EnabledAt: at(75 * day), ReviewOnPush: 1,
    IncludeFileContext: 1, MinSeverity: 1, MaxComments: 20, IgnorePaths: '', ...settings,
  })
  const storefront = repo('storefront', { IgnorePaths: '*.generated.ts\nstorybook/' })
  const payments = repo('payments-api', { PromptId: security, ProviderId: anthropic, Model: 'claude-opus-5-6', BlockOn: 2, DoubleCheck: 1, MonthlyBudgetUsd: 60 })
  const mobile = repo('mobile-app', { ProviderId: bedrock })
  repo('docs-site', { Private: 0, CollaboratorsOnly: 1, Enabled: 0, EnabledAt: null })
  repo('infrastructure', { Enabled: 0, EnabledAt: null })
  repo('data-pipeline', { Enabled: 0, EnabledAt: null })

  db.prepare('update Users set CreatedAt = ?').run(at(80 * day))
  const person = (name, email, more, ago) => insert('Users', { Name: name, Email: email, PasswordHash: 'none', Role: 'Member', SecurityStamp: 'none', AllRepositories: 1, CreatedAt: at(ago), ...more })
  person('Jordan Lee', 'jordan@example.com', { CanReview: 1 }, 70 * day)
  const priya = person('Priya Nair', 'priya@example.com', { AllRepositories: 0, CanReview: 1 }, 41 * day)
  const link = db.prepare('pragma table_info("UserRepositories")').all().map((c) => c.name)
  for (const id of [storefront, mobile]) insert('UserRepositories', { [link.find((c) => c.startsWith('Repo'))]: id, [link.find((c) => c.startsWith('User'))]: priya })
  person('Alex Kim', 'alex@example.com', {}, 12 * day)

  const prices = { 'claude-opus-5-6': [4, 20], 'claude-sonnet-5-6': [2, 10], 'eu.amazon.nova-pro-v1:0': [0.8, 3.2] }
  db.prepare('insert into ModelPrices (Model, InputPerMillion, OutputPerMillion) values (?, ?, ?)').run('eu.amazon.nova-pro-v1:0', 0.8, 3.2)

  let commentId = 9000
  const sha = () => Array.from({ length: 40 }, () => '0123456789abcdef'[between(0, 15)]).join('')
  // The app sorts by id, so these are only saved, oldest first, once all of them are known.
  const planned = []
  const review = (r) => (planned.push(r), r)
  const save = ({ ago, seconds = between(45, 190), model = 'claude-opus-5-6', findings = [], posted = true, ...row }) => {
    const [input, output] = [row.InputTokens ?? between(30, 160) * 1000, row.OutputTokens ?? between(2, 9) * 1000]
    const [i, o] = prices[model]
    const repoName = db.prepare('select FullName from Repositories where Id = ?').get(row.RepositoryId).FullName
    const id = insert('Reviews', {
      PrUrl: `https://github.com/${repoName}/pull/${row.PrNumber}`, HeadSha: sha(), Additions: between(8, 420), Deletions: between(0, 160), FilesReviewed: between(2, 18),
      Trigger: 'Opened', Status: 'Completed', PromptId: row.RepositoryId === payments ? security : general, PromptVersion: row.RepositoryId === payments ? 3 : 1,
      ProviderId: model.startsWith('eu.') ? bedrock : anthropic, ProviderKind: model.startsWith('eu.') ? 'Bedrock' : 'Anthropic', Model: model, Risk: 'Low', Summary: 'A small, focused change.',
      InputTokens: input, OutputTokens: output, CostUsd: (input * i + output * o) / 1e6, QueuedAt: at(ago), StartedAt: at(ago - 2000), CompletedAt: at(ago - 2000 - seconds * 1000), Attempts: 1, ...row,
    })
    for (const f of findings) insert('Findings', { ReviewId: id, State: 'Open', ...(posted ? { GitHubCommentId: ++commentId } : {}), ...f })
    return id
  }

  // A history for the charts.
  const titles = [
    'Cache product images at the edge', 'Fix rounding in the tax summary', 'Move session storage to Redis', 'Add address autocomplete', 'Upgrade the HTTP client', 'Retry webhooks with backoff',
    'Show delivery dates in the cart', 'Remove the old search endpoint', 'Add an export for invoices', 'Handle expired cards at checkout', 'Split the order service tests', 'Support Apple Pay on the web',
    'Load translations on demand', 'Log slow queries', 'Paginate the customer list', 'Add dark mode to settings', 'Validate webhook signatures', 'Refresh tokens in the background',
  ]
  const authors = ['mtorres', 'jlee-dev', 'pnair', 'okafor-c', 'hweber']
  const problems = [
    [3, 'Security', 'Any signed-in customer can read every invoice'], [3, 'Bug', 'A failed payment is marked as paid'], [2, 'Bug', 'The last page is skipped when the count is a multiple of 50'],
    [2, 'Reliability', 'The connection is never returned to the pool'], [2, 'Performance', 'One query for each row in the list'], [2, 'Security', 'The signature is compared in a way that leaks timing'],
    [1, 'Testing', 'Nothing covers the empty cart'], [1, 'Reliability', 'The timeout is longer than the caller waits'], [1, 'Maintainability', 'The same mapping exists in two places'], [1, 'Bug', 'The error is swallowed here'],
    [0, 'Documentation', 'The comment describes the old behavior'], [0, 'Style', 'This flag reads as its opposite'],
  ]
  let next = 0
  for (let d = 58; d >= 1; d--) {
    const weekend = [0, 6].includes(new Date(now - d * day).getUTCDay())
    for (let n = weekend ? between(0, 1) : between(1, d < 30 ? 5 : 4); n > 0; n--) {
      const RepositoryId = pick([storefront, storefront, payments, mobile])
      const model = RepositoryId === mobile ? 'eu.amazon.nova-pro-v1:0' : pick(['claude-opus-5-6', 'claude-opus-5-6', 'claude-sonnet-5-6'])
      const findings = Array.from({ length: Math.max(0, between(-2, 4)) }, () => pick(problems)).filter((p, i, all) => all.indexOf(p) === i && (p[0] < 3 || random() < 0.5)).map(([Severity, Category, Title]) => ({
        Path: pick(['src/orders/service.ts', 'src/checkout/cart.ts', 'src/api/customers.ts', 'src/webhooks/handler.ts']), Line: between(10, 240), Severity, Category, Title, Body: 'See the title.',
        State: Severity >= 2 || random() < 0.6 ? 'Fixed' : pick(['Open', 'Dismissed']), ThumbsUp: random() < 0.35 ? 1 : 0, ThumbsDown: random() < 0.07 ? 1 : 0,
      }))
      const worst = Math.max(0, ...findings.map((f) => f.Severity))
      review({ ago: d * day + between(1, 8) * hour, RepositoryId, PrNumber: 300 + (58 - d) * 3 + n, PrTitle: titles[next++ % titles.length], PrAuthor: pick(authors), model, findings, Risk: ['Low', 'Low', 'Medium', 'High'][worst], Trigger: pick(['Opened', 'Opened', 'Push']) })
    }
  }

  // Merged while something serious was open.
  for (const [PrNumber, PrTitle, ago, ...found] of [[488, 'Move session storage to Redis', 2 * day, 2, 2], [484, 'Add an export for invoices', 5 * day, 3]]) {
    review({ ago: ago + 3 * hour, RepositoryId: storefront, PrNumber, PrTitle, PrAuthor: 'okafor-c', Risk: 'High', findings: found.map((s, i) => ({ Path: 'src/api/invoices.ts', Line: 31 + i * 12, Severity: s, Category: 'Security', Title: problems.find((p) => p[0] === s)[2], Body: 'See the title.' })) })
    insert('PullStates', { RepositoryId: storefront, PrNumber, Closed: 1, MergedAt: at(ago) })
  }

  // The review the guide walks through, on its second commit.
  const hero = { RepositoryId: payments, PrNumber: 482, PrTitle: 'Retry failed payouts', PrAuthor: 'mtorres', Additions: 214, Deletions: 38 }
  review({ ...hero, ago: 5 * hour, Risk: 'High', Summary: 'Adds a job that retries failed payouts.', findings: [
    { Path: 'src/Payouts/RetryJob.cs', Line: 27, Severity: 2, Category: 'Reliability', State: 'Fixed', Title: 'One failed payout stops the whole batch', Body: 'An exception ends the loop, so the payouts after it wait until tomorrow.' },
    { Path: 'src/Payouts/PayoutClient.cs', Line: 88, Severity: 1, Category: 'Reliability', Title: 'The bank gets no request timeout', Body: 'The default is 100 seconds, which is longer than the job may run for one payout. Set `Timeout` to 15 seconds.' },
  ] })
  const main = review({
    ...hero, ago: 38 * minute, seconds: 94, Trigger: 'Push', Risk: 'High', FilesReviewed: 6, FilesSkipped: 1, SkippedFiles: 'Ignored\tpackages.lock.json', InputTokens: 148_200, OutputTokens: 5_900,
    Summary: 'Failed payouts are now retried by a nightly job, up to five times, with the attempts stored next to each payout. Handling each payout on its own is a good fix. **The retry can still pay someone twice** when the bank accepts a payment and the answer gets lost, so that should be fixed before merging.',
    DroppedFindings: 'src/Payouts/RetryJob.cs: The list of payouts may be null. The repository returns an empty list, never null.',
    findings: [
      { Path: 'src/Payouts/RetryJob.cs', StartLine: 41, Line: 43, Severity: 3, Category: 'Bug', Title: 'A retry can pay the same person twice', ThumbsUp: 2,
        Body: 'If the bank accepts the payment but the response times out, `SendAsync` throws and the payout stays `Failed`. The next run sends it again **as a new payment**.\n\nSend the payout id as the idempotency key. The bank then ignores the second request.',
        Suggestion: 'await client.SendAsync(payout, idempotencyKey: payout.Id.ToString(), ct);' },
      { Path: 'src/Payouts/PayoutsController.cs', Line: 65, Severity: 2, Category: 'Security', Title: 'Anyone signed in can start a retry',
        Body: 'The new endpoint has no policy, so it falls back to "signed in". Add `[Authorize(Policy = "Finance")]`, as the other actions in this controller have.' },
      { Path: 'tests/Payouts/RetryJobTests.cs', Line: 12, Severity: 1, Category: 'Testing', State: 'Dismissed', Title: 'Nothing tests the fifth attempt', Body: 'The job should give up after five attempts, but the tests stop at two.' },
    ],
  })

  const failed = review({ ago: 3 * hour, seconds: 21, RepositoryId: mobile, PrNumber: 487, PrTitle: 'Upgrade the camera library', PrAuthor: 'hweber', model: 'eu.amazon.nova-pro-v1:0', Status: 'Failed', Risk: null, Summary: null, FilesReviewed: 0, Attempts: 1, Error: 'AWS returned an error: The security token included in the request is invalid.', CostUsd: 0, InputTokens: 0, OutputTokens: 0 })
  const waiting = review({ ago: 6 * minute, RepositoryId: storefront, PrNumber: 496, PrTitle: 'Load translations on demand', PrAuthor: 'pnair', Status: 'Queued', NextAttemptAt: at(-14 * minute), Risk: null, Summary: null, FilesReviewed: 0, Attempts: 2, Error: 'Anthropic rate limit reached. Retry in a few minutes.', CompletedAt: null, StartedAt: null, CostUsd: null, InputTokens: 0, OutputTokens: 0 })
  const backup = review({
    ago: 26 * hour, RepositoryId: storefront, PrNumber: 493, PrTitle: 'Support Apple Pay on the web', PrAuthor: 'jlee-dev', model: 'eu.amazon.nova-pro-v1:0', FallbackReason: 'Anthropic failed. Anthropic returned an error: Overloaded.', Risk: 'Medium', FilesReviewed: 9, FilesSkipped: 2,
    SkippedFiles: 'TooLarge\tsrc/checkout/apple-pay-certificates.json\nIgnored\tpackage-lock.json', Summary: 'Adds Apple Pay as a payment method at checkout, behind a feature flag. The flow for approved payments looks right.',
    findings: [{ Path: 'src/checkout/applePay.ts', Line: 57, Severity: 2, Category: 'Bug', Title: 'Cancelling leaves the button disabled', Body: '`oncancel` never sets `busy` back to `false`, so the customer has to reload the page to try again.', Suggestion: 'session.oncancel = () => setBusy(false)' }],
  })
  insert('PullStates', { RepositoryId: storefront, PrNumber: 493, Paused: 1 })
  review({ ago: minute, RepositoryId: storefront, PrNumber: 497, PrTitle: 'Show delivery dates in the cart', PrAuthor: 'okafor-c', Status: 'Running', Risk: null, Summary: null, CompletedAt: null, CostUsd: null, InputTokens: 0, OutputTokens: 0 })
  review({ ago: 90 * minute, RepositoryId: payments, PrNumber: 480, PrTitle: 'Validate webhook signatures', PrAuthor: 'jlee-dev', DryRun: 1, Trigger: 'Manual', RequestedBy: 'Jordan Lee', posted: false, findings: [{ Path: 'src/Webhooks/Signature.cs', Line: 19, Severity: 2, Category: 'Security', Title: problems[5][2], Body: 'Use a constant-time comparison.' }], Risk: 'Medium' })

  // Two prompts on the same three pull requests.
  const comparison = insert('Comparisons', { RepositoryId: payments, CreatedAt: at(2 * day) })
  const same = (Path, Line, Severity, Category, Title, Body) => ({ Path, Line, Severity, Category, Title, Body })
  const twice = same('src/Payouts/RetryJob.cs', 43, 3, 'Bug', 'A retry can pay the same person twice', 'The request has no idempotency key, so a lost answer leads to a second payment.')
  const open = same('src/Payouts/PayoutsController.cs', 65, 2, 'Security', 'Anyone signed in can start a retry', 'The endpoint has no policy.')
  const compared = [
    [482, 'Retry failed payouts', [twice, same('src/Payouts/RetryJob.cs', 12, 0, 'Style', 'The class could be sealed', 'Nothing inherits from it.')], [{ ...twice, Line: 41 }, open]],
    [480, 'Validate webhook signatures', [], [same('src/Webhooks/Signature.cs', 19, 2, 'Security', problems[5][2], 'Use a constant-time comparison, such as `CryptographicOperations.FixedTimeEquals`.')]],
    [476, 'Log slow queries', [same('src/Data/QueryLogger.cs', 30, 1, 'Performance', 'The full query text is logged', 'Large batches make large log lines.')], [same('src/Data/QueryLogger.cs', 31, 2, 'Security', 'Account numbers end up in the log', 'The parameters are written out with the query.')]],
  ]
  for (const [PrNumber, PrTitle, a, b] of compared)
    for (const [Variant, PromptId, PromptVersion, findings] of [['A', general, 1, a], ['B', security, 3, b]])
      review({ ago: 2 * day, RepositoryId: payments, PrNumber, PrTitle, PrAuthor: 'mtorres', ComparisonId: comparison, Variant, PromptId, PromptVersion, RequestedModel: 'claude-opus-5-6', DryRun: 1, Trigger: 'Manual', posted: false, findings })

  for (const r of planned.toSorted((a, b) => b.ago - a.ago)) r.id = save(r)
  db.prepare('insert into ThreadReplies (FindingId, GitHubCommentId, Done, Error, CreatedAt) select Id, 77001, 1, ?, ? from Findings where ReviewId = ?').run('AWS returned an error: Too many requests.', at(20 * hour), backup.id)

  db.exec('delete from AuditEntries')
  for (const [ago, Who, What] of [
    [79 * day, 'sam@example.com', 'Connected a GitHub App'], [79 * day, 'sam@example.com', 'Added an AI provider'], [70 * day, 'sam@example.com', 'Added a person'], [41 * day, 'sam@example.com', 'Changed what priya@example.com may do'],
    [21 * day, 'sam@example.com', 'Added a prompt'], [6 * day, 'sam@example.com', 'Changed the prompt Payments and security'], [6 * day, 'sam@example.com', 'Changed the settings of acme/payments-api'],
    [2 * day, 'jordan@example.com', 'Started a comparison'], [27 * hour, 'sam@example.com', 'Changed settings'], [35 * minute, 'jordan@example.com', 'Changed the state of a finding on tests/Payouts/RetryJobTests.cs in acme/payments-api #482'],
  ]) insert('AuditEntries', { At: at(ago), Who, What })

  db.prepare('update Settings set PublicUrl = ?, MonthlyBudgetUsd = 200').run('https://gander.example.com')
  db.exec('commit')
  db.close()
  return { main: main.id, failed: failed.id, waiting: waiting.id, backup: backup.id, comparison, payments, security }
}

/** Pretends the app was made by an older version of Gander. */
export function forgetAccess(path) {
  const db = new DatabaseSync(path)
  db.prepare('update Installations set MissingAccess = ?').run('Checks: Read and write\nthe Pull request review comment event')
  db.close()
}
