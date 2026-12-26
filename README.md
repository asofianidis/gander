# Gander

Self-hosted AI code review for GitHub pull requests. When a pull request opens, Gander sends the diff to the model you chose, with the prompt you wrote, and posts what it finds as inline comments.

It runs on your server, with your own Anthropic, OpenAI or AWS Bedrock account. Code goes from GitHub to your server to your model provider, and nowhere else, unless you turn on [alerts](#alerts).

![The overview dashboard, showing reviews, findings and spend per day](docs/overview.png)

## What it does

- **Reviews pull requests** with inline comments and suggested changes, and reviews what changed when new commits arrive, without repeating itself.
- **Uses your prompt.** Write one for the whole organization or one per repository. Every edit is a new version, and you can try a prompt on a real pull request without posting anything.
- **Works with your models.** Anthropic, OpenAI, any OpenAI-compatible server, or anything in the Bedrock model catalog, chosen per repository.
- **Shows how it is going.** Findings by severity and category, time, spend, how many findings get fixed, and how often people found the comments helpful, by repository, model and prompt version.

## Get started

You need Docker with Compose.

```bash
git clone https://github.com/asofianidis/gander.git
cd gander
docker compose up -d --build
```

Open http://localhost:8080 and create the admin account. The checklist on the overview page covers the rest:

1. **Connect GitHub.** Gander creates a private GitHub App on your account or organization. GitHub asks you to confirm.
2. **Install the app** and choose which repositories it can see.
3. **Add an AI provider** and pick a model.
4. **Turn on a repository.** Pull requests opened from then on are reviewed.

With many repositories, set up **Defaults** on the Repositories page first. New repositories start with them, including whether they are reviewed at all, and you can apply them to several existing ones at once.

On a public server, set `GANDER_SETUPTOKEN` before the first start so nobody else can create the admin account.

### Server requirements

| | Recommended minimum | On AWS EC2 |
| --- | --- | --- |
| CPU | 2 vCPUs, arm64 or x86-64 | `t4g.small` (arm64) or `t3.small` (x86-64) |
| Memory | 2 GB, plus 2 GB of swap | 2 GB in both. The script below adds the swap |
| Disk | 20 GB | `gp3` volume |
| System | 64-bit Linux with Docker and Compose 2.24 or newer | Ubuntu 24.04 |

The models run at your provider, so Gander itself is light: it uses about 250 MB of memory when idle. Most of the memory is for building the image. Go up to 4 GB (`t4g.medium`) if you raise `GANDER_MAXCONCURRENTREVIEWS` well above 2 or run other things on the server.

The server needs outbound HTTPS to GitHub and your model provider. Inbound, it only needs port 443 (and 80 for certificates), and only if you want a [public address](#does-it-need-a-public-address).

### Launch on AWS EC2

This script creates an instance with the specs above, connects over SSH, and installs and starts Gander. Run it on your own computer, from a clone of this repository. It needs [AWS CLI v2](https://docs.aws.amazon.com/cli/latest/userguide/getting-started-install.html), signed in to your account.

```bash
scripts/launch-ec2.sh                              # Private, reached through an SSH tunnel
scripts/launch-ec2.sh --domain gander.example.com  # Public, with HTTPS
```

It shows what it will create and asks before it starts, because AWS charges for it. At the end it prints how to open Gander, the setup token for the first admin account, and the commands to delete everything again.

- **Without a domain**, only SSH is open, and only to your current IP address. If that changes, update the security group. The server's own address changes when you stop and start the instance.
- **With a domain**, the script reserves a fixed IP address and tells you which DNS record to add. [Caddy](https://caddyserver.com) gets the certificate.

Gander is in `/opt/gander` on the server. Use `sudo` for the `git` and `docker compose` commands in this README. For Bedrock, you can attach an IAM role to the instance instead of using an access key. See `scripts/launch-ec2.sh --help` for the region, instance type and other options.

### Does it need a public address?

No. With a public HTTPS address, GitHub notifies Gander and reviews start right away. On localhost or a private network, Gander checks for new pull requests every five minutes. It picks the right mode from the URL you enter when connecting GitHub, and you can change it in Settings.

With a public address, Gander also looks for pull requests it missed when it starts and once an hour, so a restart or an upgrade does not lose any. Comments made while it is down are not picked up.

To move to a public address later, disconnect GitHub and connect it again with the new URL. Settings and history are kept.

Behind a reverse proxy, set `BEHIND_PROXY=true` so sign-in limits and secure cookies work from the real client address. Only do this if the proxy is the only way in.

## Using it

Comment on a pull request to tell Gander what to do. This works for anyone with access to the repository, and needs a public address.

| Comment | What it does |
| --- | --- |
| `/gander review` | Reviews the pull request now |
| `/gander pause` | Stops reviews of new commits on this pull request. One that already started still finishes |
| `/gander resume` | Starts them again, and reviews what was missed |
| `/gander help` | Lists the commands |

If a repository's settings make the check fail for serious findings, it also fails for commits that were not reviewed because of a pause. Pausing is not a way around the review.

**Reply to a finding** to ask about it or to disagree. Gander looks at the code again and answers, and withdraws the finding if you are right. It stays out of threads where several people are talking, unless a reply starts with `/gander`. Reply `/gander dismiss` to dismiss a finding without discussion. This works for collaborators, needs a public address, and counts towards spend.

Gander keeps track of what it reported. When a later commit fixes a finding, its comment is marked as fixed, and every review lists what is still open. You can also change this on the review page. Gander tries to resolve the thread on GitHub too, which some GitHub setups do not allow for apps that cannot push.

Each review also shows up as a check named **Gander** on the commit. By default it never fails. In a repository's settings you can make it fail while a serious finding is open, or if the review could not run, and then make the check required in GitHub's branch rules. Dismissing or fixing the finding clears it.

Pull requests your settings leave out, such as ones from bots, get a neutral check so that a required check does not hold them up. Use **Re-run** on the check to ask for a review. For merge queues, a GitHub App connected with an earlier version also needs the permission **Merge queues: Read-only** and the **Merge group** event.

The overview lists pull requests that were merged while a critical or major finding was still open. Open one to see what is left, and mark it as fixed or dismiss it to clear it from the list.

If you connected GitHub with an earlier version of Gander, the GitHub page lists the access the app still needs.

React to a comment with 👍 or 👎 to rate it. Gander reads reactions once an hour for two weeks.

The model is shown recent findings that were dismissed or voted down in the repository, so it raises fewer like them. On public repositories only dismissals count, because anyone can react there.

If GitHub or the model provider has a temporary problem, Gander tries again after 1, 4 and 16 minutes. If it still cannot finish, it says so on the pull request. Files it could not cover are listed in the review.

![A review with three findings](docs/review.png)

**Double-check serious findings**, in a repository's settings, has the model try to disprove its major and critical findings before posting them. The review page lists what it left out and why. It is off by default because it uses more tokens.

### Comparing prompts and models

**Compare** runs two prompts or models on up to ten pull requests you pick, and shows side by side what each one found, how long it took and what it cost. Findings within a few lines of each other count as the same. Nothing is posted.

### What the model sees

Along with the diff, Gander sends each changed file in full, code elsewhere in the repository that uses the names being changed, and the repository's `AGENTS.md` (or `CLAUDE.md`). Each can be turned off per repository. The search goes by name, so it can miss uses or include unrelated ones.

It also sends the title and text of issues the pull request closes, such as with "Fixes #12", so the review can say when a change does not do what was asked. Only issues in the same repository are used.

### Settings in the repository

Add a `.gander.yml` to keep review rules next to the code. Everything in it is optional:

```yaml
instructions: Money is always decimal. Flag any use of float.
guidelines: [docs/style.md]   # Files to add to the prompt
ignore: ["*.generated.ts"]    # On top of the ignored paths in the app
min_severity: major           # nit, minor, major or critical
max_comments: 10
paths:
  - path: "migrations/**"
    instructions: Check that every migration can be rolled back.
```

This file and the guidelines are read from the branch being merged into, so a pull request cannot change its own rules.

## AI providers

| Provider | What you need |
| --- | --- |
| Anthropic | An API key |
| OpenAI | An API key. For Ollama, vLLM or another compatible server, set the base URL. The key is then optional |
| AWS Bedrock | An access key, or an IAM role on the server. Model access must be granted in your AWS account |

For Bedrock, the IAM policy needs these actions:

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Effect": "Allow",
      "Action": ["bedrock:ListFoundationModels", "bedrock:ListInferenceProfiles", "bedrock:InvokeModel"],
      "Resource": "*"
    }
  ]
}
```

Each provider can have a **backup** that takes over when it fails, such as during an outage or when its quota runs out. The review page says when that happened and why. Your code then goes to the backup provider as well, so only choose one you may send it to. Comparisons never use it.

Spend is an estimate based on the prices in Settings. Anthropic list prices are filled in. Add your own for other providers, or the review shows no cost.

Set a **monthly budget** in Settings to stop reviews when estimated spend reaches it. A repository can have a smaller one of its own, so that a busy one does not use up everything. Models without a price do not count towards it.

## Alerts

Gander can post to a Slack or Microsoft Teams channel about critical findings, reviews that failed, and the budget reaching 80% and running out. Set it up in Settings with an incoming webhook (Slack) or a workflow that posts when a webhook request is received (Teams). Messages include repository names, pull request titles and finding titles, so pick a channel whose members may see those.

## People

Add people in Settings. Admins can change everything. Members can only look, unless you let them run reviews, and you can limit them to some repositories.

**Activity**, in Settings, shows admins who changed what over the last year. Each review also names whoever asked for it.

### Single sign-on

Gander can sign people in through any OpenID Connect provider, such as Google, Okta, Entra ID or Keycloak. Register `https://YOUR-HOST/api/auth/oidc/callback` as the redirect URL there, then set:

| Variable | Purpose |
| --- | --- |
| `GANDER_OIDC__AUTHORITY` | The provider's issuer URL, such as `https://accounts.google.com` |
| `GANDER_OIDC__CLIENTID` and `GANDER_OIDC__CLIENTSECRET` | From the provider |
| `GANDER_OIDC__NAME` | Shown on the sign-in button |
| `GANDER_OIDC__ALLOWEDDOMAINS` | Email domains, separated by commas, whose people get a read-only account on first sign-in. Without it, an admin has to add them |
| `GANDER_OIDC__TRUSTEMAIL` | Set to `true` if your provider does not say whether emails are verified, as with Entra ID. Only do this if people cannot choose their own address there |

People are matched to accounts by email. Password sign-in keeps working, unless you set `GANDER_OIDC__DISABLEPASSWORDS` to `true`. Try single sign-on first. If it ever breaks, remove the variable and restart to get back in with a password.

### Locked out

If no admin can sign in, reset a password on the server:

```bash
docker compose exec gander dotnet Gander.Api.dll reset-password you@example.com
```

## Configuration

Almost everything is set in the app. These environment variables cover the rest:

| Variable | Default | Purpose |
| --- | --- | --- |
| `GANDER_SETUPTOKEN` | none | Required to create the first admin account, when set |
| `GANDER_MAXCONCURRENTREVIEWS` | `2` | Reviews that run at the same time |
| `GANDER_DATADIR` | `/data` in Docker | Where the database and encryption keys live |
| `GANDER_GITHUB__APIURL` | `https://api.github.com` | For GitHub Enterprise Server, `https://HOST/api/v3` |
| `GANDER_GITHUB__WEBURL` | `https://github.com` | For GitHub Enterprise Server, `https://HOST` |

## Security

- API keys and the GitHub App's private key are encrypted in the database. The encryption keys are in the same data directory, so **protect that directory and its backups like a password**.
- The GitHub App can read code comment on pull requests and report checks. It has no permission to push or merge, and Gander never approves a pull request.
- Pull request text is untrusted, and a pull request can try to talk the model into a good review. Gander tells the model to ignore instructions in the code and gives it no tools, so the worst case is a misleading comment. A failing check can be talked round the same way, so do not use reviews as your only merge gate.
- On a public repository anyone can open a pull request, and each review costs tokens. **Collaborators only** is on by default for public repositories added from now on. Check it on the ones you added earlier, and set a monthly budget as a second limit.

To report a vulnerability, use [GitHub's private reporting](https://github.com/asofianidis/gander/security/advisories/new).

## Backups and upgrades

Everything is in the `gander-data` volume. To back it up while Gander runs:

```bash
docker compose exec -T gander dotnet Gander.Api.dll backup > gander.tar.gz
```

To go back to a backup:

```bash
docker compose stop
docker compose run --rm -T --entrypoint sh gander -c 'rm -f /data/gander.db* && tar xzf - -C /data' < gander.tar.gz
docker compose up -d
```

The file holds the encryption keys along with the database, so keep it as safe as a password.

By default reviews are kept for good. Finding text can quote code, so Settings can remove it after a while. The numbers behind the dashboard stay. Backups you made earlier still have the text.

`/healthz` answers 200 while the app can read its database, and 503 when it cannot. The container uses it to report its own health.

```bash
git pull
docker compose up -d --build
```

The database is upgraded on start.

### Releases

To publish a release, open **Actions > Publish** on GitHub, press **Run workflow** and choose whether to raise the patch, minor or major version. It works out the next number, starting at `v1.0.0`, publishes an image for amd64 and arm64 as `ghcr.io/asofianidis/gander`, and creates a GitHub release with notes. Pushing a tag such as `v1.2.3` also publishes an image, for when you want to pick the number yourself. To run a released version instead of building it, use `docker compose pull` and then `docker compose up -d --no-build`.

## Development

You need the .NET 10 SDK and Node 24.

```bash
dotnet run --project src/Gander.Api   # API on http://localhost:5080
cd web && npm install && npm run dev  # Admin app on http://localhost:5173
```

```bash
dotnet test                  # Backend tests, against an in-memory GitHub
cd web && npm run check      # Lint, test and build the frontend
```

| Path | Contents |
| --- | --- |
| `src/Gander.Api/Reviews` | Queue, prompt building, diff parsing and posting |
| `src/Gander.Api/Ai` | Provider clients |
| `src/Gander.Api/GitHub` | GitHub App, webhooks and repository sync |
| `src/Gander.Api/Alerts` | Slack and Teams messages |
| `src/Gander.Api/Analytics` | Dashboard data and reaction sync |
| `web/src` | React admin app |

After changing an entity, add a migration with `dotnet tool restore && dotnet ef migrations add NAME --project src/Gander.Api -o Data/Migrations`.

## License

[MIT](LICENSE)
