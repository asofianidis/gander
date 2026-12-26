# Working with reviews on GitHub

This is for anyone whose pull requests Gander reviews. You do not need an account in the admin app.

> Commands, replies and re-running a check need Gander to have a [public address](github.md#public-or-private-address). If nothing happens when you use them, ask your admin.

## What you get

When you open a pull request, Gander posts a review with:

- **A summary** of the change, how risky it is to merge, and how many problems it found.
- **Comments on the lines** with a problem. Each has a severity, a category, an explanation, and sometimes a suggested change you can commit from GitHub.
- **A check named Gander** on the commit.

When you push more commits, it reviews what changed. It does not repeat what it already said, and marks a comment as fixed when the problem is gone. If there is nothing new to say, it does not post again.

Drafts and pull requests from bots are left out unless your admin included them.

### Severities

| Severity | Meaning |
| --- | --- |
| Critical | An outage, lost data or a security hole |
| Major | A bug that users will run into |
| Minor | A real but limited problem |
| Nit | Polish |

Gander can be wrong. Treat a finding like a comment from a colleague: check it, then fix it or say why not.

## Answer a finding

**Fix it.** Push the fix. Gander looks again and marks the finding as fixed.

**Reply to it** to ask a question or to disagree. Gander looks at the code again and answers. If you are right, it withdraws the finding. If several people are talking in a thread, it stays out unless a reply starts with `/gander`. It answers at most 10 times in one thread.

**Dismiss it** by replying `/gander dismiss`. Use this when you have decided and do not want a discussion.

**Rate it** with 👍 or 👎 on the comment. Your team sees how helpful the comments are. In private repositories, Gander also raises fewer findings like the ones voted down.

Replies work for people with access to the repository, if your admin left **Answer replies** on.

## Commands

Write one of these as a normal comment on the pull request:

| Comment | What it does |
| --- | --- |
| `/gander review` | Reviews the pull request now, even a draft |
| `/gander pause` | Stops reviews of new commits on this pull request. One that already started still finishes |
| `/gander resume` | Starts them again, and reviews what was missed |
| `/gander help` | Lists the commands |

Gander reacts to your comment to show that it saw it. Commands work for people with access to the repository.

## The Gander check

| Result | When |
| --- | --- |
| Passed | No findings are open |
| Neutral | Findings are open but do not block, some files were not reviewed, or the pull request was left out |
| Failed | A finding is open that your team decided must be fixed or dismissed first |

By default the check never fails. If your admin set it to fail for serious findings, it also fails when a review could not run or reviews are paused, so pausing is not a way around it.

To clear a failed check, fix or dismiss the findings it lists. If the review itself failed, press **Re-run** on the check or comment `/gander review`.

## What Gander reads

- The diff
- The changed files in full
- Code elsewhere in the repository that uses what you changed
- The title and text of issues the pull request closes, such as with "Fixes #12". Gander can then tell you when the change does not do what was asked
- The repository's `AGENTS.md` or `CLAUDE.md`, and what your team put in [`.gander.yml`](repositories.md#settings-in-the-repository)

Your admin can turn some of these off. Lock files, minified files and similar generated files are skipped. Very large pull requests may not be covered in full, and the review then lists the files it left out. Smaller pull requests get better reviews.
