# Gander

Self-hosted AI code review for GitHub pull requests. When a pull request opens, Gander sends the diff to the model you chose, with the prompt you wrote, and posts what it finds as inline comments.

It runs on your server, with your own Anthropic, OpenAI or AWS Bedrock account. Code goes from GitHub to your server to your model provider, and nowhere else, unless you turn on [alerts](docs/administration.md#alerts).

![The overview, showing reviews, findings and spend per day](docs/screenshots/overview.webp)

**[See every screen](docs/screens.md)** · **[Read the documentation](docs/README.md)**

## What it does

- **Reviews pull requests** with inline comments and suggested changes. When new commits arrive, it reviews what changed, without repeating itself, and marks what was fixed.
- **Talks back.** Reply to a finding to ask about it or disagree. Gander looks again, and withdraws it if you are right.
- **Uses your prompt.** Write one for the whole organization or one per repository. Every edit is a new version, and you can try a prompt on a real pull request without posting anything.
- **Works with your models.** Anthropic, OpenAI, any OpenAI-compatible server, or anything in the Bedrock model catalog, chosen per repository.
- **Can block merging** while a serious finding is open, through a check on GitHub.
- **Shows how it is going.** Findings, time, spend, how many findings get fixed, and how often people found the comments helpful, by repository, model and prompt version.

![A review with its summary, findings and details](docs/screenshots/review.webp)

## Get started

You need Docker with Compose 2.24 or newer.

```bash
git clone https://github.com/asofianidis/gander.git
cd gander
docker compose up -d --build
```

Open http://localhost:8080 and create the admin account. The checklist on the overview covers the rest: connect GitHub, install the app, add an AI provider and turn on a repository. [Getting started](docs/getting-started.md) shows each step.

On a server that others can reach, [set a setup token](docs/getting-started.md#1-start-gander) before the first start, so nobody else can create the admin account. For AWS, there is [a script](docs/operations.md#launch-on-aws-ec2) that creates a server and installs Gander on it.

Gander does not need a public address. Without one, it checks for new pull requests every five minutes, but replies and commands on GitHub do not work. See [Public or private address](docs/github.md#public-or-private-address).

## Documentation

| Guide | For |
| --- | --- |
| [Working with reviews on GitHub](docs/pull-requests.md) | Everyone whose pull requests are reviewed |
| [Reviews](docs/reviews.md) and [Prompts](docs/prompts.md) | People who use the admin app |
| [Getting started](docs/getting-started.md), [GitHub](docs/github.md), [Repositories](docs/repositories.md), [AI providers](docs/providers.md), [People and settings](docs/administration.md) | Admins |
| [Running Gander](docs/operations.md) and [Troubleshooting](docs/troubleshooting.md) | Whoever runs the server |
| [Development](docs/development.md) | Contributors |

## Security

The GitHub App can read code, comment and report checks. It cannot push or merge. Keys are encrypted in the database, but the encryption keys are stored next to it, so protect the data directory and its backups like a password. A pull request can try to talk the model into a good review, so do not use reviews as your only merge gate. [More about security](docs/operations.md#security).

To report a vulnerability, use [GitHub's private reporting](https://github.com/asofianidis/gander/security/advisories/new).

## License

[MIT](LICENSE)
