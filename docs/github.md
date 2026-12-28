# Connecting GitHub

Gander works through a GitHub App that belongs to you. Nobody else can use it, and it only sees the repositories you choose. One instance can work with [several apps](#several-organizations), such as one for each organization.

## Create the app

Open **GitHub** in the admin app, fill in the form and press **Continue on GitHub**.

![The form for connecting GitHub](screenshots/github-connect.webp)

- **Where should the app live?** Choose the organization whose repositories you want reviewed. You need to be an owner of it. A private app can only be installed on the account it belongs to.
- **URL of this instance.** The address people use to open Gander. It decides how Gander hears about pull requests. See [below](#public-or-private-address).

The link to GitHub works for one hour. After GitHub creates the app, press **Install the app** and choose the repositories. To change that choice later, press **Change access**.

![The GitHub page when connected](screenshots/github.webp)

### Permissions

| Permission | Access | Used for |
| --- | --- | --- |
| Contents | Read | Reading the code, `.gander.yml` and guidelines |
| Pull requests | Read and write | Reading pull requests and posting comments |
| Checks | Read and write | The **Gander** check |
| Issues | Read | Reading the issues a pull request closes |
| Metadata | Read | Listing repositories. GitHub requires it |
| Merge queues | Read | Letting a merge queue continue when the check is required |

It cannot push, merge or approve.

## Several organizations

A private app only works for the account that owns it. To review another organization's repositories with the same instance, press **Connect another app** on the **GitHub** page, enter that organization and install the new app there. There is no limit, and every app uses the same webhook address.

- **Each app is on its own.** It has its own key and webhook secret, and can only act on its own repositories. Syncing one still works when another fails.
- **Filter by organization** on the overview and the pages for reviews and repositories. The filter shows up once there are repositories from more than one.
- **A repository that two apps can see** is reviewed by the first one that found it. If that one is disconnected, deleted on GitHub or loses access, the other takes over at the next sync.

AI providers, prompts, the defaults for new repositories, the budget for everything, alerts and the schedule for checking are shared. A repository can have its own provider, prompt and budget.

> [!IMPORTANT]
> Members who can see every repository also see those of an organization you add later. If the organizations should not see each other's code, first limit each member under **Settings**. Admins always see everything. If they need separate admins, run separate instances.

## Public or private address

| | Public HTTPS address | Localhost or a private network |
| --- | --- | --- |
| How Gander hears about pull requests | GitHub tells it right away | It checks every 5 minutes |
| Answers to replies, and `/gander` commands | Yes | No |
| **Re-run** on a check | Yes | No |
| Merge queues, when the check is required | Yes | No |

Gander picks the right way from the address you enter when connecting. Addresses without a dot, addresses ending in `.local` or `.internal`, and private IP addresses count as private.

You can change how often it checks under **Checking for pull requests** in Settings, from every minute to once a day.

With a public address, Gander also looks for pull requests it missed when it starts and once an hour, so a restart does not lose any. Comments made while it is down are not picked up.

### Move to a public address later

1. Put Gander behind HTTPS. See [Behind a reverse proxy](operations.md#behind-a-reverse-proxy).
2. Open Gander at the new address.
3. On the **GitHub** page, press **Disconnect** on every app, then connect each one again with the new address and install the new apps.
4. Delete the old apps on GitHub.
5. If **Check on a schedule** is still on in Settings, turn it off.

Settings and history are kept.

## Use an app you already created

Press **Use an app I already created** and enter its App ID, private key and webhook secret.

![The form for an existing app](screenshots/github-existing-app.webp)

Give the app the [permissions above](#permissions). To hear about pull requests right away, set its webhook to `https://YOUR-HOST/api/webhooks/github` with a secret, and subscribe it to these events: **Pull request**, **Pull request review comment**, **Issue comment**, **Repository** and **Merge group**. Without a webhook, leave the secret blank and turn on **Check on a schedule** in Settings.

## Update an app from an earlier version

An app created with an earlier version of Gander may lack access that newer features need. The **GitHub** page lists what is missing and how to add it.

![A list of the access an older app is missing](screenshots/github-missing-access.webp)

For merge queues, check the app yourself: it needs the permission **Merge queues: Read-only** and the event **Merge group**. The page does not report those.

## Merge queues

If you make the **Gander** check required and use a merge queue, Gander passes the check for the queue's own commits. The pull requests in it were already reviewed.

## GitHub Enterprise Server

Set `GANDER_GITHUB__APIURL` and `GANDER_GITHUB__WEBURL` before connecting. See [Environment variables](operations.md#environment-variables).

## Disconnect

**Disconnect** stops reviews of that app's repositories and keeps your settings and history. The app stays on GitHub until you delete it there.
