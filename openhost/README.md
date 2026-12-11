# OpenHost Panel

A hosting control panel for **Linux and Windows** servers, with SolidCP-like features
(resellers, hosting plans, quotas, websites, databases, DNS, FTP) and a new cross-platform design.
This folder is independent of the FuseCP code in the rest of the repository.

Design proposal (Vietnamese): https://claude.ai/artifact/SL6VWMXY5GTNawTGbKk691

Status:
- Phase 0 (foundation) and phase 1 (Linux: Nginx + PHP-FPM, MariaDB, PowerDNS, Pure-FTPd, Let's Encrypt) are done
  and verified on Ubuntu 24.04.
- Per-server service roles are done: a plan can put web, MySQL, SQL Server and DNS on different servers.
- Phase 2 Windows providers (IIS, SQL Server, IIS FTP) are written and unit-tested, but not yet run on a real
  Windows Server. Let's Encrypt on Windows is not done yet.

## Layout

| Path | What it is |
| --- | --- |
| `src/OpenHost.Panel` | ASP.NET Core (.NET 10) panel: REST API, auth, reseller tree, plans/quotas, job queue, gRPC gateway for agents |
| `src/OpenHost.Agent` | Agent for managed servers; one codebase, runs as a systemd service or a Windows service |
| `src/OpenHost.Contracts` | gRPC protocol between panel and agent (`Protos/agent.proto`) |
| `src/OpenHost.Providers.Linux` | Nginx + PHP-FPM, MariaDB, PowerDNS (HTTP API), Pure-FTPd, certbot |
| `src/OpenHost.Providers.Windows` | IIS (appcmd), SQL Server (sqlcmd), IIS FTP |
| `src/OpenHost.Providers.Abstractions` | Platform-neutral service interfaces (`IWebServer`, `IDatabaseServer`, `IDnsServer`...) and `IJobHandler` |
| `web/` | React + TypeScript admin UI (Vite); `npm run build` writes into the panel's `wwwroot` |
| `tests/OpenHost.Tests` | API and end-to-end agent tests against an in-memory panel |

## How it works

1. An admin adds a server in the panel and gets a one-time enrollment token plus an install command.
2. The install script downloads the agent, which sends a CSR with the token to `POST /api/agent/enroll`.
   The panel's private CA signs a client certificate bound to that server.
3. The agent opens a gRPC stream to the panel over mutual TLS. The server needs **no inbound port**.
4. The panel stores work as jobs in PostgreSQL and pushes them down the stream; the agent runs the matching
   `IJobHandler` and reports the result. Jobs left unanswered after a disconnect are re-queued
   (handlers must be idempotent).

## Run locally

Requirements: .NET 10 SDK, Node 20+, and PostgreSQL 16 (or SQLite in Development).

```bash
# UI
cd web && npm install && npm run build && cd ..

# Panel (Development uses SQLite and creates admin / admin-change-me)
dotnet run --project src/OpenHost.Panel        # https://localhost:5001

# Tests
dotnet test
```

Production settings (environment variables): `ConnectionStrings__Panel`, `Panel__Jwt__Key` (32+ chars),
`Panel__PublicUrl`, `Panel__Bootstrap__AdminPassword` (first start only), `Panel__DataDir` (holds the agent CA key: back it up).
PostgreSQL schema changes go through EF Core migrations in `src/OpenHost.Panel/Data/Migrations`
(`dotnet ef migrations add <Name> --project src/OpenHost.Panel`).

## Install the panel directly on Linux (no Docker)

The panel runs as a self-contained binary under systemd; no .NET runtime or Docker is needed on the target.

```bash
# On a build machine (.NET 10 SDK + Node 20+): builds UI, panel and all three agents
deploy/build-panel.sh linux-x64            # -> artifacts/openhost-panel-linux-x64.tar.gz

# On the panel server (Ubuntu/Debian or RHEL-family), as root
tar xzf openhost-panel-linux-x64.tar.gz && cd openhost-panel-linux-x64
./install-panel.sh --url https://panel.example.com:8443 \
    [--port 8443] [--cert fullchain.pem --key privkey.pem] \
    [--db-host localhost --db-name openhost --db-user openhost --db-password ...] \
    [--admin-password ...] [--no-start]
```

First install: installs PostgreSQL if missing and creates the database and role, creates a self-signed
certificate unless `--cert/--key` are given, writes settings to `/etc/openhost/panel.env` (0640, root:openhost),
and prints the generated admin password once. The service `openhost-panel` runs as user `openhost`
(`CAP_NET_BIND_SERVICE` lets it use port 443).

| Path | Content |
|---|---|
| `/opt/openhost-panel` | binaries (previous version kept in `/opt/openhost-panel.old`) |
| `/etc/openhost/panel.env` | settings: DB connection, JWT key, URL, certificate paths |
| `/var/lib/openhost` | data dir: agent CA key, Data Protection keys, `downloads/` with agent binaries (back it up) |

Logs: `journalctl -u openhost-panel -f`.

### Versions and upgrades

Panel and agents share one version. `build-panel.sh` takes it from `$OPENHOST_VERSION`, else from a git tag
`openhost-vX.Y.Z` on HEAD, else `<Directory.Build.props version>-dev.<UTC time>` (so every dev build is newer).
Pushing a tag such as `openhost-v0.2.0` runs `.github/workflows/openhost-release.yml`, which tests, builds the
linux-x64 and linux-arm64 packages and publishes them with `SHA256SUMS` as a GitHub release (a `-suffix` makes it
a pre-release).

1. **Panel:** back up the database (`sudo -u postgres pg_dump openhost > backup.sql`), unpack the new package and run
   `./install-panel.sh` again. `panel.env` and data are kept, EF Core migrations run at start, agents reconnect.
2. **Agents:** the new package puts its agent binaries and `VERSION` into `downloads/`. The Servers page then marks
   older agents and offers **Cập nhật** per server or **Cập nhật tất cả**. The `agent.update` job makes the agent:
   download its binary from the panel over its mTLS connection, check the SHA-256 the panel sent, run it with
   `version`, keep the running binary as `openhost-agent.old`, and hand over to a watchdog outside its own process
   tree (`systemd-run` transient unit on Linux, a detached PowerShell on Windows). The watchdog restarts the service
   and waits 2 minutes for the new agent to write `update-ok` after the panel welcomed it; otherwise it puts the old
   binary back and restarts again. Agents older than 0.2.0 do not have the job: re-run the install command once.

## Agent

```bash
dotnet publish src/OpenHost.Agent -c Release -r linux-x64 -o out/linux   # or -r win-x64
```

Copy the resulting single file to `<Panel__DataDir>/downloads/openhost-agent-linux-x64`
(Windows: `openhost-agent-win-x64.exe`) so the install scripts in `wwwroot/install/` can download it.
Manual use: `openhost-agent enroll --panel <url> --token <token>`, then `openhost-agent run`.

Agents connect to the panel's HTTPS endpoint directly. If you put a reverse proxy in front of the panel,
it must pass TLS through for gRPC (client certificates are checked by Kestrel).

## Services on a server (`providers.json`)

Quickest way: let the install command set the server up for its roles (pick them in the panel's install dialog,
or add the option yourself). It installs and configures the services, then writes `providers.json`:

```bash
# Linux (Debian/Ubuntu): web = nginx + PHP-FPM + Pure-FTPd + certbot, db = MariaDB, dns = PowerDNS (SQLite, API on 127.0.0.1)
curl -fsSL https://PANEL/install/agent.sh | sudo bash -s -- --panel https://PANEL --token TOKEN \
    --role web,db,dns [--php 8.3] [--email admin@example.vn] [--waf] [--ns ns1.example.vn,ns2.example.vn] \
    [--hosting-root /data/hosting]
```

```powershell
# Windows: web = IIS + CGI + IIS FTP (PHP from C:\PHP\<version>), db = existing SQL Server (SYSTEM made sysadmin)
& ([scriptblock]::Create((iwr -useb https://PANEL/install/agent.ps1))) -Panel https://PANEL -Token TOKEN `
    -Role web,db [-Email admin@example.vn] [-SqlServer .\SQLEXPRESS] [-HostingRoot D:\Hosting] [-FtpRoot D:\Hosting-ftp]
```

Website files live under `os.hostingRoot`: `<root>/<account>/<domain>/public_html`. The default is
`/var/www/openhost` on Linux and `C:\inetpub\openhost` on Windows (IIS FTP site root `C:\inetpub\openhost-ftp`,
or `<HostingRoot>-ftp`). Pick the folder when installing (`--hosting-root` / `-HostingRoot`, or the field in the
install dialog), or set `"os": { "hostingRoot": "/data/hosting" }` in `providers.json` before creating websites.
Folders are derived from the root each time a site is applied, so the agent refuses to change the root while the
old one still holds accounts: move the account folders first (on Linux also `usermod -d NEWHOME USER` for each
`oh*` account), then save `providers.json` and re-apply the websites; FTP accounts keep their old path until they
are saved again.

A db server without the web role makes MariaDB listen on all addresses (`--db-remote` forces it when web is on the
same machine): allow port 3306 only from the web servers. PowerDNS listens on all addresses, or on the main IPv4 when
systemd-resolved holds 127.0.0.53:53 (`--dns-listen` to change). An existing `providers.json` is backed up first.
`--skip-packages` only writes the file. On other distributions, install the services and write the file by hand:

The agent turns on only the services listed in `providers.json` in its data directory
(`/var/lib/openhost-agent` on Linux, `C:\ProgramData\OpenHost\Agent` on Windows). It reports them to the panel,
which shows them as the server's roles (web, mysql, mssql, dns).

Linux web + database server:

```json
{
  "nginx": { "enabled": true, "phpVersions": ["8.3"] },
  "certbot": { "enabled": true, "email": "admin@example.vn" },
  "mariaDb": { "enabled": true },
  "pureFtpd": { "enabled": true }
}
```

WAF (ModSecurity v3 + OWASP CRS) on nginx: install `libnginx-mod-http-modsecurity modsecurity-crs`
(Debian/Ubuntu), then add `"waf": { "enabled": true }` inside the `nginx` section. Each website can then be
switched between `off`, `detect` (log only, matches go to the site's error log) and `on` (block with 403).
CRS file paths can be changed with `waf.crsIncludes`.

Nginx upgrade from the panel (admin > Servers > a Linux web server > Nginx): checks the running, installed and
newest package version, then upgrades nginx together with its `nginx-*` / `libnginx-mod-*` packages from the
server's own repositories (keeping config files), runs `nginx -t` and restarts nginx. If the config test fails,
nginx is not restarted. Set `nginx.upgrade.restartCommand` (default `systemctl restart nginx`) or
`nginx.upgrade.enabled: false` in `providers.json`. To get newer mainline versions, add the nginx.org repository
on the server first; note its package does not ship Debian's `libnginx-mod-*` modules (ModSecurity).

Dedicated MariaDB server: `{ "mariaDb": { "enabled": true } }`. MariaDB must listen on the network
(`bind-address = 0.0.0.0`). Database users are created only for the web server's IP addresses.

Windows web + SQL Server:

```json
{
  "iis": { "enabled": true, "phpVersions": { "8.3": "C:\\PHP\\8.3\\php-cgi.exe" } },
  "msSql": { "enabled": true, "server": ".\\SQLEXPRESS" },
  "iisFtp": { "enabled": true },
  "letsEncrypt": { "enabled": true, "email": "admin@example.vn" }
}
```

Let's Encrypt on Windows is built into the agent (ACME, HTTP-01 through the site's folder): certificates go to
`LocalMachine\WebHosting`, IIS gets an `https/*:443:<name>` binding per domain with SNI, and the agent renews
certificates 30 days before expiry (`renewDaysBefore`, checked every `renewCheckHours`). Use `"staging": true` to
test without hitting rate limits. "Force HTTPS" needs the IIS URL Rewrite module; without it the panel hides it.

Windows needs these first: IIS with the CGI feature for PHP, the FTP Server role service, and `sqlcmd`.
The agent service account must be sysadmin on SQL Server. FTP names are limited to 20 characters there,
because they are local Windows accounts.

Service settings from the panel (admin > Servers > a server > "Cấu hình dịch vụ"): server-wide settings of each
enabled service, read live from the server and applied by the agent, plus an editor for `providers.json`.

| Service | Settings | How it is applied |
|---|---|---|
| nginx | worker_processes, worker_connections, client_max_body_size, keepalive/body/send/fastcgi timeouts, gzip, server_tokens | edits the main/events/http blocks of `nginx.conf`, `nginx -t` (rolled back on failure), reload |
| PHP (each version, Linux and IIS) | memory_limit, upload_max_filesize, post_max_size, max_execution/input_time, max_input_vars, max_file_uploads, display_errors, date.timezone, OPcache | edits `php.ini` (`php.ini-production` seeds it on Windows), `php-fpm -t` + reload / recycles the OpenHost app pools |
| Pure-FTPd | PassivePortRange, ForcePassiveIP, MaxClientsNumber, MaxClientsPerIP, MaxIdleTime | files in `/etc/pure-ftpd/conf`, restart |
| MariaDB | max_connections, innodb_buffer_pool_size, max_allowed_packet, wait_timeout, tmp/heap table size, slow query log, bind_address | `70-openhost-tuning.cnf`, restart (rolled back if it does not start) |
| IIS | upload limit (requestFiltering), app pool idle timeout / recycling / queue, static & dynamic compression, error pages, FastCGI timeouts and instances for PHP | `appcmd set config /commit:apphost`, no restart |
| IIS FTP | passive port range, external IP, max connections, idle timeout | appcmd, restarts ftpsvc |
| SQL Server | max/min server memory, MAXDOP, cost threshold, optimize for ad hoc, user connections | `sp_configure` + `RECONFIGURE` (user connections restarts the local instance) |

An empty field means "back to the default". Values are validated by type on the agent before any file is written.
Saving `providers.json` keeps a `.bak.<time>` copy and restarts the agent so services are enabled or disabled.
Per-site uploads on nginx now follow the server-wide `client_max_body_size` (64m is added to `nginx.conf` if unset).

DNS (either OS, PowerDNS reached over its HTTP API):

```json
{ "powerDns": { "enabled": true, "apiUrl": "http://127.0.0.1:8081", "apiKey": "...", "nameservers": ["ns1.example.vn.", "ns2.example.vn."] } }
```
