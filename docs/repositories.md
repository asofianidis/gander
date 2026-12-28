# Repositories

**Repositories** lists everything your GitHub Apps can see. Switch on the ones you want reviewed. Turning one on does not review pull requests that are already open.

![The list of repositories](screenshots/repositories.webp)

If a repository is missing, press **Manage access** to give the app access to it on GitHub, then **Sync**.

## Settings

Click a repository to change how it is reviewed.

![The settings of a repository](screenshots/repository.webp)

### When to review

| Setting | What it does |
| --- | --- |
| Review new pull requests | The main switch. While it is off, `/gander` commands do not work either |
| Review again on new commits | Reviews what changed since the last review, without repeating findings |
| Include drafts | Otherwise a draft is reviewed when it is marked as ready |
| Include bots | Such as Dependabot and Renovate |
| Answer replies | Answers people with access to the repository when they reply to a finding. Also needed for `/gander dismiss`. Counts towards spend |
| Collaborators only | Skips pull requests from people without access to the repository. New public repositories always start with this on, because anyone can open a pull request there and each review costs tokens |
| Monthly budget in US dollars | Reviews of this repository stop for the month at this amount. See [Budgets](providers.md#budgets) |

### Prompt and model

Choose a [prompt](prompts.md), a [provider](providers.md) and a model for this repository, or leave them on the default.

### What to report

| Setting | What it does |
| --- | --- |
| Lowest severity to report | Leaves out anything less severe. See [Severities](pull-requests.md#severities) |
| Most comments per review | From 1 to 100. The most severe findings are kept |
| Fail the check on GitHub | See [Block merging](#block-merging) |
| Ignored paths | See [Ignored paths](#ignored-paths) |
| Send whole files | Gives the model each changed file in full along with the diff. Finds more, and uses more tokens. Files over 60,000 characters are left out |
| Send code that uses what changed | Searches the rest of the repository for the names a pull request changes, so the model can spot callers it breaks. The search goes by name, so it can miss uses or include unrelated ones |
| Double-check serious findings | Has the model try to disprove its critical and major findings before posting them. Fewer false alarms, for about one more request per review |
| Learn from feedback | Shows the model findings from the last 180 days that people dismissed or voted down, so it raises fewer like them. In public repositories only dismissals count, because anyone can react there |
| Follow the repository's guidelines | Adds `AGENTS.md`, or `CLAUDE.md` if there is none, to the prompt |

### Ignored paths

One pattern per line, written like a `.gitignore`: `*.generated.ts` matches in any folder, `docs/` matches a folder and everything in it. Exceptions that start with `!` are not supported.

These are always ignored: common lock files, `*.min.js`, `*.min.css`, `*.map`, `*.snap`, `*.svg`, and the folders `node_modules`, `vendor` and `dist`.

## Block merging

By default the **Gander** check never fails. To keep serious problems from being merged:

1. In the repository's settings, set **Fail the check on GitHub** to the lowest severity that should block.
2. On GitHub, open **Settings > Rules** for the repository and make the **Gander** check required for your main branch.

The check fails while a finding that severe is open, and clears when it is fixed or dismissed. It also fails if the review could not run, went over budget or is paused. Pull requests your settings leave out get a neutral check, so they are not held up.

A pull request can try to talk the model out of a finding, so do not make this your only gate.

## Defaults for new repositories

Press **Defaults** on the **Repositories** page to choose the settings that new repositories start with, including whether they are reviewed at all.

![The settings for new repositories](screenshots/repository-defaults.webp)

Changing the defaults does not change repositories that are already there.

## Change several at once

Select repositories to turn them on or off together, or to replace their settings with the defaults. **Apply defaults** leaves them on or off as they were. It also does not turn off **Collaborators only** for public repositories.

![Three repositories selected, with buttons to turn them on, turn them off or apply the defaults](screenshots/repositories-several.webp)

## Settings in the repository

Add a file named `.gander.yml` to the root of a repository to keep review rules next to the code. Everything in it is optional:

```yaml
instructions: Money is always decimal. Flag any use of float.
guidelines: [docs/style.md]
ignore: ["*.generated.ts"]
min_severity: major
max_comments: 10
paths:
  - path: "migrations/**"
    instructions: Check that every migration can be rolled back.
```

| Key | What it does |
| --- | --- |
| `instructions` | Added to the prompt |
| `guidelines` | Up to 5 files to add to the prompt, up to 20,000 characters each |
| `ignore` | Added to the ignored paths in the app |
| `min_severity` | `nit`, `minor`, `major` or `critical`. Replaces the setting in the app |
| `max_comments` | From 1 to 100. Replaces the setting in the app |
| `paths` | Instructions that only apply when a matching file changed |

The file and the guidelines are read from the branch being merged into, so a pull request cannot change its own rules. If the file is not valid, the review says so and goes ahead without it.
