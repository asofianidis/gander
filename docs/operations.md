# Running Gander

Gander is one container with a SQLite database in a volume. Run these commands in the folder with `compose.yaml`.

## Requirements

| | Recommended minimum | On AWS EC2 |
| --- | --- | --- |
| CPU | 2 vCPUs, arm64 or x86-64 | `t4g.small` (arm64) or `t3.small` (x86-64) |
| Memory | 2 GB, plus 2 GB of swap | 2 GB in both. The script below adds the swap |
| Disk | 20 GB | `gp3` volume |
| System | 64-bit Linux with Docker and Compose 2.24 or newer | Ubuntu 24.04 |

The models run at your provider, so Gander itself is light: it uses about 250 MB of memory when idle. Most of the memory is for building the image. Go up to 4 GB (`t4g.medium`) if you raise `GANDER_MAXCONCURRENTREVIEWS` well above 2 or run other things on the server.

The server needs outbound HTTPS to GitHub and your model provider. Inbound, it only needs port 443 (and 80 for certificates), and only if you want a [public address](github.md#public-or-private-address).

Run one instance only. Two cannot share a database.

## Launch on AWS EC2

This script creates an instance with the specs above, connects over SSH, and installs and starts Gander. Run it on your own computer, from a clone of this repository. It needs [AWS CLI v2](https://docs.aws.amazon.com/cli/latest/userguide/getting-started-install.html), signed in to your account.

```bash
scripts/launch-ec2.sh                              # Private, reached through an SSH tunnel
scripts/launch-ec2.sh --domain gander.example.com  # Public, with HTTPS
```

It shows what it will create and asks before it starts, because AWS charges for it. At the end it prints how to open Gander, the setup token for the first admin account, and the commands to delete everything again.

- **Without a domain**, only SSH is open, and only to your current IP address. If that changes, update the security group. The server's own address changes when you stop and start the instance.
- **With a domain**, the script reserves a fixed IP address and tells you which DNS record to add. [Caddy](https://caddyserver.com) gets the certificate.

| Option | Purpose |
| --- | --- |
| `--domain HOST` | Serve Gander at `https://HOST` |
| `--type TYPE` | Instance type. Default `t4g.small` |
| `--disk GB` | Disk size, at least 20 |
| `--region REGION` | AWS region. By default, the one from your AWS CLI settings |
| `--ssh-cidr CIDR` | Addresses that may use SSH. By default, your current one |
| `--yes` | Do not ask before creating anything |

Gander is in `/opt/gander` on the server. Use `sudo` there for the `git` and `docker compose` commands on this page. For Bedrock, you can attach an IAM role to the instance instead of using an access key.

## Environment variables

Almost everything is set in the app. These cover the rest. Put them in a file named `.env` next to `compose.yaml`, then run `docker compose up -d`.

| Variable | Default | Purpose |
| --- | --- | --- |
| `GANDER_SETUPTOKEN` | none | Required to create the first admin account, when set |
| `BEHIND_PROXY` | `false` | Set to `true` behind a reverse proxy |
| `GANDER_MAXCONCURRENTREVIEWS` | `2` | Reviews that run at the same time, from 1 to 32 |
| `GANDER_DATADIR` | `/data` in Docker | Where the database and encryption keys live |
| `GANDER_GITHUB__APIURL` | `https://api.github.com` | For GitHub Enterprise Server, `https://HOST/api/v3` |
| `GANDER_GITHUB__WEBURL` | `https://github.com` | For GitHub Enterprise Server, `https://HOST` |
| `GANDER_OIDC__...` | none | See [Single sign-on](administration.md#single-sign-on) |

`BEHIND_PROXY` is read by `compose.yaml`. If you run the image without it, set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` instead.

## Behind a reverse proxy

For a public address, put a proxy with HTTPS in front, such as Caddy or nginx. It has to pass on `X-Forwarded-For` and `X-Forwarded-Proto`. Set `BEHIND_PROXY=true`, so that sign-in limits, secure cookies and single sign-on see the real address.

Only do this if the proxy is the only way in, because Gander then believes those headers. If the proxy runs on the same server, keep port 8080 private with a `compose.override.yaml`:

```yaml
services:
  gander:
    ports: !override
      - "127.0.0.1:8080:8080"
```

With Caddy, HTTPS takes one command: `caddy reverse-proxy --from gander.example.com --to localhost:8080`.

## Backups

Everything is in the `gander-data` volume. To back it up while Gander runs:

```bash
docker compose exec -T gander dotnet Gander.Api.dll backup > gander.tar.gz
```

The file holds the encryption keys along with the database, so **keep it as safe as a password**.

To go back to a backup:

```bash
docker compose stop
docker compose run --rm -T --entrypoint sh gander -c 'rm -f /data/gander.db* && tar xzf - -C /data' < gander.tar.gz
docker compose up -d
```

To move to another server, make a backup, set up Gander there and restore it.

## Upgrades

Run this on any computer that can reach the server over SSH, from a clone of this repository:

```bash
scripts/upgrade.sh --server ubuntu@gander.example.com --key ~/.ssh/YOUR_KEY
```

Or on the server itself, in the folder with `compose.yaml`:

```bash
scripts/upgrade.sh
```

It shows what is new and asks before it continues. Then it builds the new version while the old one keeps running, stops Gander, makes a backup, and starts the new version. If that does not start, it puts the old version and its data back, and `backups/last-failure.log` says what went wrong.

| Option | Purpose |
| --- | --- |
| `--server USER@HOST` | The server to upgrade, or a name from your SSH settings |
| `--key FILE` | Private key for SSH. By default, the one from your SSH settings |
| `--dir DIR` | The folder with `compose.yaml`. By default, `/opt/gander` on a server |
| `--yes` | Do not ask before upgrading |

The computer needs `bash` and `ssh`. On Windows, use WSL or Git Bash. The server gets the code from GitHub, so changes on your computer are not sent to it.

For a server made by the AWS script, the key is the `~/.ssh/gander-...` file on the computer that made it. The security group only lets in that computer's address, so to upgrade from somewhere else, allow that address on port 22 too.

Backups go to the `backups` folder, which keeps the last 5 from upgrades. They are on the same disk as Gander, so they do not replace [your own backups](#backups).

To upgrade by hand, make a backup first. Then:

```bash
git pull
docker compose up -d --build
```

The database is upgraded on start. An older version may not work with an upgraded database, so to go back, restore the backup too.

To run the latest [release](https://github.com/asofianidis/gander/releases) instead of building it, once one has been published:

```bash
docker compose pull
docker compose up -d --no-build
```

After an upgrade, look at the **GitHub** page. It says if the app needs [more access](github.md#update-an-app-from-an-earlier-version) for new features.

## Health and logs

`/healthz` answers 200 while the app can read its database, and 503 when it cannot. The container uses it to report its own health.

```bash
docker compose ps
docker compose logs -f gander
```

## Locked out

If no admin can sign in, reset a password on the server. This prints a new one:

```bash
docker compose exec gander dotnet Gander.Api.dll reset-password you@example.com
```

## Security

- **Protect the data directory and its backups like a password.** API keys and the GitHub App's private key are encrypted in the database, but the encryption keys are in the same directory.
- **The GitHub App cannot push or merge.** It can read code, comment on pull requests and report checks. Gander never approves a pull request.
- **Pull request text is untrusted.** A pull request can try to talk the model into a good review. Gander tells the model to ignore instructions in the code and gives it no tools, so the worst case is a misleading comment. A failing check can be talked round the same way, so do not use reviews as your only merge gate.
- **On a public repository anyone can open a pull request**, and each review costs tokens. **Collaborators only** starts turned on for new public repositories. Check it on ones you added with an earlier version, and set a monthly budget as a second limit.
- **Code goes to your model provider**, and to its backup if you set one. [Alerts](administration.md#alerts) send titles to Slack or Teams. Nothing else leaves your server.
- Sessions last 14 days. Sign-in is limited to 10 tries a minute from one address.

To report a vulnerability, use [GitHub's private reporting](https://github.com/asofianidis/gander/security/advisories/new).
