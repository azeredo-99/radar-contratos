# Deploying

Everything runs on one server with Docker: PostgreSQL, Elasticsearch, the API, the worker, and Caddy, which serves the web app, forwards `/api` to the API and gets the HTTPS certificate. The files are in [`deploy/`](../deploy) and the images are built from the [`Dockerfile`](../Dockerfile).

```
internet ──443──> web (Caddy: web app, /api → api)
                     │ front network
                   api ──┐
                worker ──┤ backend network (internal: no ports, no route out)
                         ├── postgres
                         └── elasticsearch
                worker ──> dados.gov.pt (outbound network, for the weekly download)
```

## What the server needs

Measured on the full data (2012 to 2026, 2 318 805 contracts):

| | |
|---|---|
| Memory | 8 GB should be enough: Elasticsearch takes its 2 GB heap plus file cache, and the worker peaked at 283 MB loading two years. |
| Disk | 60 GB: PostgreSQL holds 10 GB, the index 825 MB (twice that while it is rebuilt), the yearly files 624 MB, and the daily backups the rest. |
| CPU | 2 cores or more. In the containers, loading two years (484 680 contracts) took 4 minutes and the entities 65 s; the full data is about five times larger. |
| Architecture | x86-64 or ARM64: every image has both. |
| System | Linux with Docker Engine and the Compose plugin, ports 80 and 443 open, and `vm.max_map_count` at least 262144 for Elasticsearch. |

## First start

On the server, as a user in the `docker` group:

```sh
git clone <repository> /opt/radar && cd /opt/radar
echo 'vm.max_map_count=262144' | sudo tee /etc/sysctl.d/99-elasticsearch.conf && sudo sysctl --system

cp deploy/.env.example deploy/.env
chmod 600 deploy/.env
# fill in RADAR_DOMAIN and POSTGRES_PASSWORD (openssl rand -base64 32); leave alerts empty for now

docker compose -f deploy/compose.yml --env-file deploy/.env up -d --build
```

Point the domain's A (and AAAA) records at the server before the first start: Caddy asks Let's Encrypt for the certificate as soon as it starts.

Then load the data once. The worker downloads every yearly file from dados.gov.pt, builds the entities and signals and indexes them:

```sh
docker compose -f deploy/compose.yml --env-file deploy/.env run --rm worker ingest
```

From then on the `worker` service runs the weekly update on its own, on Mondays at 04:00 Lisbon time.

## Turning on email alerts

1. Get an SMTP account from a transactional email service and set up its SPF and DKIM records for the sending domain.
2. In `deploy/.env`, set `ALERTS_SIGNING_KEY` (`openssl rand -base64 48`), `ALERTS_FROM_ADDRESS` and the `SMTP_*` values.
3. `docker compose -f deploy/compose.yml --env-file deploy/.env up -d`: the API and the worker read the same key. `/api/status` then says `"alerts": true` and the web app offers alerts.

Keep the key: changing it breaks the cancel links in emails already sent ([ADR-0007](adr/0007-email-alerts.md)).

## Updating

```sh
cd /opt/radar && git pull
docker compose -f deploy/compose.yml --env-file deploy/.env up -d --build
```

The `migrate` service applies new migrations before the API starts. When a change alters the search mapping, the next weekly update rebuilds the index on its own; `run --rm worker reindex` does it at once.

## Commands

All of them are `docker compose -f deploy/compose.yml --env-file deploy/.env …`:

| | |
|---|---|
| `ps`, `logs -f api` | State and logs. Caddy logs each request as JSON. |
| `run --rm worker ingest --year 2026` | Load one year now. |
| `run --rm worker signals`, then `run --rm worker reindex` | Recompute the signals and update the search. |
| `run --rm worker alerts` | Send the alerts for the latest indexed run, if they weren't sent. |
| `exec postgres psql -U radar` | A SQL prompt. |

## Backups

`deploy/backup.sh` writes a compressed `pg_dump` of PostgreSQL to `deploy/backups/` and keeps 14 days. Elasticsearch needs no backup: `reindex` rebuilds it from PostgreSQL. Run it from cron and copy `deploy/backups/` off the server:

```
30 3 * * * /opt/radar/deploy/backup.sh >> /var/log/radar-backup.log 2>&1
```

To restore: `docker compose … exec -T postgres pg_restore -U radar -d radar --clean --if-exists < deploy/backups/<file>.dump`, then `run --rm worker reindex`.

Tested locally on two years of data (484 680 contracts): the dump takes 36 s and 250 MB, the restore into an empty database 1 min 53 s, and the restored database has the same number of contracts, entities and signals.

## Security

- Only Caddy has ports on the host. PostgreSQL and Elasticsearch are on an internal Docker network with no route out, so Elasticsearch runs without its own authentication.
- The API trusts `X-Forwarded-For` only with `Proxy__Trusted=true`, which the compose file sets. The API is reachable only through Caddy, which writes the header itself, so the rate limits count visitors and the header can't be forged.
- Caddy sends a Content-Security-Policy that allows only the site's own scripts, styles and fonts, plus HSTS, `nosniff` and a strict referrer policy.
- The containers run as a non-root user. Secrets live only in `deploy/.env`, which git ignores.

## Tested locally

The same compose file runs on a workstation with `CADDY_SITE=http://localhost`, `HTTP_PORT=8088` and `HTTPS_PORT=8443` in the env file. Run that way with two years of data, the migrations ran, the load, entities, signals and index went through the worker container, and the web app, the API and `/health` answered through Caddy with the security headers. The browser reported no CSP errors.
