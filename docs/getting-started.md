# Getting started

This takes you from nothing to a first review. You need:

- A computer or server with Docker and Compose 2.24 or newer. See [Requirements](operations.md#requirements).
- A GitHub account or organization you own.
- An API key for Anthropic or OpenAI, an AWS account with Bedrock, or your own OpenAI-compatible server.

## 1. Start Gander

```bash
git clone https://github.com/asofianidis/gander.git
cd gander
docker compose up -d --build
```

Then open http://localhost:8080.

> **On a server that others can reach**, set a setup token before the first start, so nobody else can create the admin account:
>
> ```bash
> echo "GANDER_SETUPTOKEN=$(openssl rand -hex 16)" > .env
> cat .env
> ```

For AWS there is a script that does all of this. See [Launch on AWS EC2](operations.md#launch-on-aws-ec2).

## 2. Create the admin account

The first person to open Gander creates the admin account. The password needs at least 10 characters. If you set a setup token, enter it here.

![The form for the first admin account](screenshots/setup.webp)

The overview then shows what is left to do.

![The overview with a checklist for connecting GitHub, installing the app, adding a provider and turning on a repository](screenshots/overview-first-start.webp)

## 3. Connect GitHub

Open **GitHub**. Choose whether the app belongs to your own account or to an organization, check the address of this instance, and press **Continue on GitHub**. GitHub asks you to confirm.

![The form for connecting GitHub](screenshots/github-connect.webp)

This creates a private GitHub App that only you control. If the address cannot be reached from the internet, such as `http://localhost:8080`, Gander checks for new pull requests every five minutes instead of being told about them. Replies and commands on GitHub do not work then. See [Public or private address](github.md#public-or-private-address).

## 4. Install the app

Press **Install the app** and choose which repositories it can see. They show up on the **Repositories** page.

## 5. Add an AI provider

Open **AI providers** and press **Add provider**. Choose the service, enter the key, press **Load models** and pick one. **Test connection** checks that it works.

![Adding an AI provider](screenshots/provider-add.webp)

More about each service is in [AI providers](providers.md).

## 6. Turn on a repository

Open **Repositories** and switch on the ones you want reviewed.

![The list of repositories, three of them turned on](screenshots/repositories.webp)

Only pull requests opened from now on are reviewed automatically. For one that is already open, press **Review a pull request** on the **Reviews** page. Choose **Dry run** there to see the result without posting anything, which is a good first test.

## 7. Open a pull request

The review shows up on GitHub as comments and a check named **Gander**, and in the admin app under **Reviews**.

![A finished review with three findings](screenshots/review.webp)

## What to do next

- Set a [monthly budget](providers.md#budgets), so a busy month has no surprises.
- [Write your own prompt](prompts.md) with what matters to your team.
- Set up [Defaults](repositories.md#defaults-for-new-repositories) before you add many repositories.
- [Add your teammates](administration.md#people), and send them the [guide for pull requests](pull-requests.md).
- Set up [backups](operations.md#backups).
