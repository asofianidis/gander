# Troubleshooting

Start with the review page in the admin app, which gives the reason when a review failed. Then look at the logs:

```bash
docker compose logs --tail 200 gander
```

## A pull request is not reviewed

Check these in order:

1. **Is the repository turned on** under **Repositories**? If it is not listed, press **Manage access**, then **Sync**.
2. **Was the pull request opened before you turned the repository on?** Those are not reviewed by themselves. Comment `/gander review`, or use **Review a pull request**.
3. **Is it left out by the settings?** Drafts, bots, and people without access can be. The **Gander** check on the commit says why, except for drafts, which get no check.
4. **Is it paused?** Comment `/gander resume`.
5. **Is the budget used up?** The review is then marked **Over budget**.
6. **Does Gander hear about it?** With a private address, it can take five minutes. With a public one, open the app's settings on GitHub and look under **Advanced > Recent Deliveries** for errors.

## Commands and replies do nothing

- They need a [public address](github.md#public-or-private-address).
- The repository must be turned on. Replies also need **Answer replies**.
- They only work for people with access to the repository. In an organization, GitHub may not show Gander that somebody with a private membership belongs to it. Make the membership public, or add them to the repository directly.
- The command must be at the start of the comment.
- If the **GitHub** page lists missing access, [update the app](github.md#update-an-app-from-an-earlier-version).

## A review failed

| Message is about | What to do |
| --- | --- |
| The key, or not being allowed | Open the provider, enter the key again and press **Test connection** |
| Quota, credit or too many requests | Check your account with the provider. A [backup provider](providers.md#backup-provider) can take over |
| A model that does not exist | Press **Load models** and choose one from the list. On Bedrock, also check that your AWS account has access to it in that region |
| Reasoning effort | The model does not support it. Set it to **Model default** |
| GitHub access | Check that the app is still installed and can see the repository |

Then press **Review again**.

## The provider cannot be reached

`localhost` in a base URL means the Gander container. See [Your own server](providers.md#your-own-server).

## Some files were not reviewed

The pull request is too large for one review, or the provider failed partway. The page lists the files and the reason. If the provider failed, press **Review again**. If the size is the problem, ignore generated files or split the pull request. The next push also makes Gander look at files it did not get to.

## A required check never finishes, or blocks a merge

- **The Gander check is missing.** The repository is turned off in Gander, or Gander is not running. A required check waits forever then.
- **It failed.** Its title says why. Fix or dismiss the findings, or press **Re-run** if the review failed.
- **A merge queue is stuck.** The app needs [access to merge queues](github.md#update-an-app-from-an-earlier-version), and Gander needs a public address.

## The review shows no cost

The model has no price. Add it under **Model prices** in Settings. This applies to new reviews.

## Signing in does not work

- **Forgotten password:** an admin can reset it in Settings. If no admin can sign in, see [Locked out](operations.md#locked-out).
- **Too many attempts:** wait a minute. If this happens to everyone at once behind a proxy, `BEHIND_PROXY=true` is missing.
- **Single sign-on refuses the redirect URL:** it must match `https://YOUR-HOST/api/auth/oidc/callback` exactly. If the provider shows an address with `http://`, set `BEHIND_PROXY=true`.
- **"Your sign-in provider has not verified your email address":** see `GANDER_OIDC__TRUSTEMAIL` in [Single sign-on](administration.md#single-sign-on).

## Findings are not useful

- Dismiss or vote down the ones that are wrong. Gander learns from it.
- Turn on **Double-check serious findings**.
- Raise **Lowest severity to report**.
- [Change the prompt](prompts.md), and compare it with the old one before you switch.

## Something else

[Open an issue](https://github.com/asofianidis/gander/issues). Remove keys and private code from logs first.
