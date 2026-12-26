# Prompts

A prompt tells the model what to look for and how to write. Each repository uses the default prompt unless you pick another in its settings.

![The list of prompts](screenshots/prompts.webp)

## Write a prompt

Gander starts with a general prompt that works for most code. Press **New prompt** to write your own.

![The form for a new prompt](screenshots/prompt-new.webp)

What helps:

- **Say what the code does and what would hurt.** "This service moves money. Look hardest at retries, rounding and who may call what."
- **Name your rules.** "Every query must filter by tenant."
- **Say what to leave out.** "Do not comment on formatting. The linter does that."
- **Keep it short.** A long list of rules makes each one count less.

You do not need to describe the format of the answer. Gander adds that itself, and shows it under **Added after your instructions**.

Rules for one repository or folder fit better in its [`.gander.yml`](repositories.md#settings-in-the-repository), next to the code.

## Versions

Every change to the instructions is saved as a new version, and each review says which version it used. **Earlier versions** shows the old ones. **Copy into editor** brings one back.

![A prompt with its earlier versions](screenshots/prompt.webp)

**Make default** uses a prompt everywhere no other was chosen. The default prompt cannot be deleted.

## Try it first

Press **Try on a pull request** to run a prompt on a real pull request. This is always a dry run: you see the result here, and nothing is posted to GitHub.

![Trying a prompt on a pull request](screenshots/prompt-try.webp)

## Compare prompts and models

**Compare** runs two prompts or models on the same pull requests. Use it before you switch to a new prompt or a cheaper model.

![The list of comparisons](screenshots/compare.webp)

Press **New comparison**, choose a repository, enter up to 10 pull request numbers, open or closed, and choose what A and B use.

![The form for a new comparison](screenshots/compare-new.webp)

The result shows what each side found, how long it took and what it cost. **Only here** marks a finding that the other side does not have. Findings within a few lines of each other count as the same.

![A comparison of two prompts](screenshots/comparison.webp)

More findings are not always better. Read what only one side found before you decide.

Nothing is posted to GitHub. Every pull request is reviewed twice, and both count towards spend.

Afterwards, the **Models** and **Prompts** tables on the [overview](reviews.md#overview) show how many findings people fix, for each model and prompt version.
