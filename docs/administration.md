# People and settings

Almost everything here is on the **Settings** page.

![The Settings page](screenshots/settings.webp)

## People

Press **Add person** and send them the password you chose. They can change it in Settings.

![Adding a person](screenshots/settings-add-person.webp)

| | Admin | Member who can run reviews | Member |
| --- | --- | --- | --- |
| See reviews, findings and settings, but never keys | Yes | Yes | Yes |
| Start and cancel reviews, run comparisons, mark findings as fixed or dismissed | Yes | Yes | No |
| Change repositories, prompts, providers, GitHub, people and settings | Yes | No | No |

Press **Edit** to change what somebody may do, reset their password, or limit a member to some repositories.

![Choosing what a member can do and see](screenshots/settings-edit-person.webp)

Changing or resetting a password signs that person out elsewhere. You cannot change your own role or remove yourself, so there is always an admin.

People only need an account for the admin app. Working with reviews on GitHub does not need one.

## Single sign-on

Gander can sign people in through any OpenID Connect provider, such as Google, Okta, Entra ID or Keycloak.

![The sign-in page with a button for single sign-on](screenshots/sign-in-single-sign-on.webp)

1. Register Gander with your provider, with `https://YOUR-HOST/api/auth/oidc/callback` as the redirect URL.
2. Add the variables below to the `.env` file next to `compose.yaml`.
3. Run `docker compose up -d` and try it.

```bash
GANDER_OIDC__AUTHORITY=https://accounts.google.com
GANDER_OIDC__CLIENTID=...
GANDER_OIDC__CLIENTSECRET=...
GANDER_OIDC__NAME=Google
GANDER_OIDC__ALLOWEDDOMAINS=example.com
```

| Variable | Purpose |
| --- | --- |
| `GANDER_OIDC__AUTHORITY` | The provider's issuer URL |
| `GANDER_OIDC__CLIENTID` and `GANDER_OIDC__CLIENTSECRET` | From the provider |
| `GANDER_OIDC__NAME` | Shown on the sign-in button |
| `GANDER_OIDC__ALLOWEDDOMAINS` | Email domains, separated by commas, whose people get a read-only account when they first sign in. Without it, an admin has to add them |
| `GANDER_OIDC__TRUSTEMAIL` | Set to `true` if your provider does not say whether emails are verified, as with Entra ID. Only do this if people cannot choose their own address there |
| `GANDER_OIDC__DISABLEPASSWORDS` | Set to `true` to turn off signing in with a password |

People are matched to accounts by email. Try single sign-on before you turn passwords off. If it ever breaks, remove that variable and run `docker compose up -d` to get back in with a password.

Behind a proxy, `BEHIND_PROXY=true` must be set, or the provider refuses the redirect URL. See [Behind a reverse proxy](operations.md#behind-a-reverse-proxy).

## Alerts

Gander can post to a Slack or Microsoft Teams channel when something needs attention:

- **Critical findings**
- **Failed reviews**, once for the same reason
- **Budget**, at 80% and when it runs out

For Slack, create an app at [api.slack.com/apps](https://api.slack.com/apps) and add an incoming webhook to it. For Teams, open **Workflows** in the channel and add the one that posts when a webhook request is received. Paste the address in Settings, save, and press **Send a test**.

Messages include repository names, pull request titles and finding titles, so pick a channel whose members may see those.

## Checking for pull requests

Turn on **Check on a schedule** when GitHub cannot reach this instance. Gander sets this for you when you connect GitHub. See [Public or private address](github.md#public-or-private-address).

## Monthly budget and model prices

See [Budgets](providers.md#budgets) and [Prices](providers.md#prices).

## Old reviews

Reviews are kept for good by default. Finding text can quote code, so you can have it removed some time after the last review of a pull request, 30 days at the earliest. This cannot be undone.

What stays: the numbers on the overview, pull request titles, file paths, the comments on GitHub, and the text in backups you made earlier.

## Activity

**Activity**, at the top of Settings, shows admins who changed what over the last year. Changes made on GitHub are not listed.

![The list of changes](screenshots/activity.webp)
