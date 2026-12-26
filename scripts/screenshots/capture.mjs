// Takes the screenshots in docs/screenshots from a throwaway instance with made-up data. See docs/development.md.
import { execFileSync, spawn } from 'node:child_process'
import { mkdirSync, mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { chromium } from 'playwright'
import sharp from 'sharp'
import { fill, forgetAccess } from './demo.mjs'

const root = join(import.meta.dirname, '../..')
const out = join(root, 'docs/screenshots')
const data = mkdtempSync(join(tmpdir(), 'gander-demo-'))
const url = 'http://localhost:8080' // Shows up in a few of the pictures.
const problems = []

if (await fetch(url).then(() => true, () => false)) throw new Error(`Something else is running on ${url}. Stop it first.`)

execFileSync('npm', ['run', 'build'], { cwd: join(root, 'web'), stdio: 'inherit' })
execFileSync('dotnet', ['build', 'src/Gander.Api', '-c', 'Release', '-v', 'q'], { cwd: root, stdio: 'inherit' })
const server = spawn('dotnet', ['src/Gander.Api/bin/Release/net10.0/Gander.Api.dll', '--urls', url, '--contentRoot', data, '--webroot', join(root, 'web/dist')], {
  cwd: root,
  // The demo has nothing to say to GitHub, so make sure it cannot.
  env: { ...process.env, GANDER_DATADIR: data, GANDER_GITHUB__APIURL: 'http://127.0.0.1:1', ASPNETCORE_ENVIRONMENT: 'Production', Logging__LogLevel__Default: 'None' },
  stdio: 'inherit',
})
const browser = await chromium.launch()

try {
  await started()
  mkdirSync(out, { recursive: true })
  const page = await open(1280)

  await visit(page, '/')
  await save(page, 'setup')
  await post(page, '/auth/setup', { email: 'sam@example.com', name: 'Sam Rivera', password: 'correct-horse' })
  await visit(page, '/')
  await save(page, 'overview-first-start')
  await visit(page, '/github')
  await save(page, 'github-connect')
  await page.getByRole('button', { name: 'Use an app I already created' }).click()
  await save(page, 'github-existing-app')

  const bedrock = { name: 'AWS Bedrock', kind: 'bedrock', defaultModel: 'eu.amazon.nova-pro-v1:0', region: 'eu-central-1' }
  await post(page, '/providers', { name: 'Anthropic', kind: 'anthropic', defaultModel: 'claude-opus-5-6', secret: 'demo' })
  await post(page, '/providers', bedrock)
  await post(page, '/providers', { name: 'Ollama', kind: 'openAI', defaultModel: 'qwen3-coder:30b', baseUrl: 'http://ollama.example.com:11434/v1' })
  await page.request.put(`${url}/api/providers/1`, { data: { name: 'Anthropic', kind: 'anthropic', defaultModel: 'claude-opus-5-6', fallbackProviderId: 2 } })
  await page.request.put(`${url}/api/alerts`, { data: { service: 'slack', url: 'https://hooks.example.com/demo', onCritical: true, onFailure: true, onBudget: true } })
  const ids = fill(join(data, 'gander.db'))

  for (const [name, path] of Object.entries({
    overview: '/', reviews: '/reviews', review: `/reviews/${ids.main}`, 'review-failed': `/reviews/${ids.failed}`, 'review-waiting': `/reviews/${ids.waiting}`,
    'review-backup-and-paused': `/reviews/${ids.backup}`, repositories: '/repositories', repository: `/repositories/${ids.payments}`, 'repository-defaults': '/repositories/defaults',
    prompts: '/prompts', 'prompt-new': '/prompts/new', compare: '/compare', comparison: `/compare/${ids.comparison}`, providers: '/providers', github: '/github', settings: '/settings', activity: '/settings/activity',
  })) {
    await visit(page, path)
    await save(page, name)
  }

  await visit(page, '/reviews')
  await page.getByRole('button', { name: 'Review a pull request' }).click()
  await save(page, 'review-start', false)

  await visit(page, '/repositories')
  for (const box of (await page.getByRole('list').last().getByRole('checkbox').all()).slice(0, 3)) await box.check()
  await save(page, 'repositories-several')

  await visit(page, `/prompts/${ids.security}`)
  await page.getByText('Version 2').click()
  await save(page, 'prompt')
  await page.getByRole('button', { name: 'Try on a pull request' }).click()
  await save(page, 'prompt-try', false)

  await visit(page, '/compare/new')
  await page.locator('select').nth(0).selectOption({ label: 'acme/payments-api' })
  await page.locator('select').nth(1).selectOption({ label: 'General review' })
  await page.locator('select').nth(3).selectOption({ label: 'Payments and security' })
  await save(page, 'compare-new')

  await visit(page, '/providers')
  await page.getByRole('button', { name: 'Add provider' }).click()
  await page.getByRole('button', { name: 'Load models' }).click()
  await page.getByRole('radio', { name: 'Claude Opus 5.6' }).check()
  await save(page, 'provider-add')
  await visit(page, '/providers')
  await page.getByRole('listitem').filter({ hasText: 'backup is' }).getByRole('button', { name: 'Edit' }).click()
  await save(page, 'provider-edit')
  await visit(page, '/providers')
  await page.getByRole('listitem').filter({ hasText: 'eu-central-1' }).getByRole('button', { name: 'Edit' }).click()
  await save(page, 'provider-bedrock')

  await visit(page, '/settings')
  await page.getByRole('button', { name: 'Add person' }).click()
  await save(page, 'settings-add-person', false)
  await page.getByRole('button', { name: 'Cancel' }).click()
  await page.getByRole('button', { name: 'Edit Priya Nair' }).click()
  await save(page, 'settings-edit-person', false)

  forgetAccess(join(data, 'gander.db'))
  await visit(page, '/github')
  await save(page, 'github-missing-access')

  const phone = await open(390, await page.context().storageState())
  for (const [name, path] of [['phone-overview', '/'], ['phone-review', `/reviews/${ids.main}`]]) {
    await visit(phone, path)
    await save(phone, name, false)
  }

  const visitor = await open(1280)
  await visit(visitor, '/')
  await save(visitor, 'sign-in')
  await visitor.route('**/api/auth/status', async (route) => route.fulfill({ json: { ...(await (await route.fetch()).json()), singleSignOn: 'Okta' } }))
  await visit(visitor, '/')
  await save(visitor, 'sign-in-single-sign-on')
} finally {
  await browser.close()
  server.kill()
  rmSync(data, { recursive: true, force: true })
}
if (problems.length > 0) {
  console.error(problems.join('\n'))
  process.exitCode = 1
}

async function started() {
  for (let i = 0; i < 60; i++) {
    if (await fetch(`${url}/healthz`).then((r) => r.ok, () => false)) return
    await new Promise((resolve) => setTimeout(resolve, 500))
  }
  throw new Error('Gander did not start.')
}

async function open(width, storageState) {
  const context = await browser.newContext({ viewport: { width, height: 800 }, deviceScaleFactor: 2, locale: 'en-US', timezoneId: 'UTC', reducedMotion: 'reduce', storageState })
  const page = await context.newPage()
  page.on('console', (m) => m.type() === 'error' && problems.push(`${page.url()}: ${m.text()}`))
  page.on('pageerror', (e) => problems.push(`${page.url()}: ${e}`))
  // The keys are made up, so the providers would not answer.
  await page.route(/\/api\/providers\/(\d+\/)?models$/, (route) => route.fulfill({
    json: [['claude-fable-5-2', 'Claude Fable 5.2'], ['claude-opus-5-6', 'Claude Opus 5.6'], ['claude-sonnet-5-6', 'Claude Sonnet 5.6'], ['claude-haiku-5-5', 'Claude Haiku 5.5']]
      .map(([id, name]) => ({ id, name, group: 'Anthropic' })),
  }))
  return page
}

async function post(page, path, body) {
  const response = await page.request.post(`${url}/api${path}`, { data: body })
  if (!response.ok()) throw new Error(`${path}: ${await response.text()}`)
}

async function visit(page, path) {
  await page.setViewportSize({ width: page.viewportSize().width, height: 800 })
  await page.goto(url + path, { waitUntil: 'networkidle' })
}

/** @param grow Shows the whole page. Without it, only what fits in the window, which keeps dialogs and forms in view. */
async function save(page, name, grow = true) {
  await page.waitForLoadState('networkidle')
  // Growing the window, instead of a full page capture, keeps the menu as tall as the page.
  const height = await page.evaluate(() => document.documentElement.scrollHeight)
  const { width } = page.viewportSize()
  if (grow && height > 800) await page.setViewportSize({ width, height })
  if (await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)) problems.push(`${name} is wider than the window`)
  await page.waitForTimeout(300)
  await sharp(await page.screenshot({ animations: 'disabled' })).webp({ lossless: true, effort: 6 }).toFile(join(out, `${name}.webp`))
  console.log(name)
}
