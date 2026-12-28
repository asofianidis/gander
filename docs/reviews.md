# Reviews

## Overview

The overview shows how reviews are going, for a period and a repository you choose. With repositories from several organizations, you can also choose one of those.

![The overview with numbers, charts and tables](screenshots/overview.webp)

- **Findings, fixed** is the share of findings that were fixed.
- **Rated helpful** is the share of 👍 among the reactions to Gander's comments. Reactions are read once an hour, for two weeks after a review.
- **Estimated spend** uses the [prices in Settings](providers.md#prices).
- **Merged with open findings** lists pull requests that went in while a critical or major finding was still open. Open one to see what is left, and mark it as fixed or dismiss it to take it off the list.
- **Models** and **Prompts** let you see which ones find things that people act on.

## All reviews

**Reviews** lists every review, newest first. Search by title, author or number, or filter by organization, repository, status and risk.

![The list of reviews](screenshots/reviews.webp)

| Status | Meaning |
| --- | --- |
| Queued | Waiting for its turn |
| Reviewing | Running now |
| Reviewed | Done |
| Failed | Could not finish. The page says why |
| Cancelled | Somebody stopped it |
| Replaced | The pull request changed or closed before the review was posted |
| Over budget | Not run, because the [monthly budget](providers.md#budgets) was used up |

**Dry run** marks reviews that were not posted to GitHub.

## One review

![A review with its summary, findings and details](screenshots/review.webp)

- **Summary and findings** are what Gander posted. **Comment on GitHub** opens the discussion there.
- **Mark as fixed**, **Dismiss** and **Reopen** change a finding here and on GitHub, including the check. Gander also tries to resolve the thread, which GitHub does not always allow.
- **Still open from earlier reviews** lists what was found before and is not fixed yet.
- **Left out after a second look** lists findings the model raised and then showed to be wrong. It appears when [Double-check serious findings](repositories.md#what-to-report) is on.
- **Skipped files** says which files were not reviewed, and why.
- **Review again** starts a new review of the pull request as it is now.

You need to be an admin, or a member who [can run reviews](administration.md#people), for the buttons.

### Why a file was skipped

| Reason | Meaning |
| --- | --- |
| Ignored | It matches the [ignored paths](repositories.md#ignored-paths) |
| Binary or renamed | There is no text change to review |
| Too large | The change to this file is too big, or GitHub did not send it |
| Over the size limit for one review | The pull request is too big to cover in one review |
| The model did not answer | The provider failed for this part |
| The monthly budget ran out | It ran out partway |

### When something goes wrong

If GitHub or the provider has a temporary problem, Gander tries again after 1, 4 and 16 minutes.

![A review that is waiting to try again](screenshots/review-waiting.webp)

If it still does not work, the review fails, and Gander says so on the pull request.

![A failed review with the reason](screenshots/review-failed.webp)

The page also says when the [backup provider](providers.md#backup-provider) did the review, and when reviews of a pull request are paused.

![A review by the backup provider, on a paused pull request](screenshots/review-backup-and-paused.webp)

## Start a review by hand

Press **Review a pull request** on the **Reviews** page, choose the repository and enter the number.

![The form for starting a review](screenshots/review-start.webp)

Turn on **Dry run** to see the result here without posting anything to GitHub. It still costs tokens.

## On a phone

The app works on small screens, and follows your system's light or dark mode.

<img src="screenshots/phone-overview.webp" alt="The overview on a phone" width="300"> <img src="screenshots/phone-review.webp" alt="A review on a phone" width="300">
