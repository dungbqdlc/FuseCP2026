# OpenHost Panel

A hosting control panel for **Linux and Windows** servers, with SolidCP-like features
(resellers, hosting plans, quotas, websites, databases, DNS, FTP) and a new cross-platform design.
This folder is independent of the FuseCP code in the rest of the repository.

Design proposal (Vietnamese): https://claude.ai/artifact/SL6VWMXY5GTNawTGbKk691

Status: **Phase 0 (foundation)**. Phase 1 adds Linux providers (Nginx + PHP-FPM, MariaDB, PowerDNS,
Pure-FTPd, Let's Encrypt); phase 2 adds Windows providers (IIS, SQL Server, IIS FTP).

## Layout

| Path | What it is |
| --- | --- |
| `src/OpenHost.Panel` | ASP.NET Core (.NET 10) panel: REST API, auth, reseller tree, plans/quotas, job queue, gRPC gateway for agents |
| `src/OpenHost.Agent` | Agent for managed servers; one codebase, runs as a systemd service or a Windows service |
| `src/OpenHost.Contracts` | gRPC protocol between panel and agent (`Protos/agent.proto`) |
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

## Agent

```bash
dotnet publish src/OpenHost.Agent -c Release -r linux-x64 -o out/linux   # or -r win-x64
```

Copy the resulting single file to `<Panel__DataDir>/downloads/openhost-agent-linux-x64`
(Windows: `openhost-agent-win-x64.exe`) so the install scripts in `wwwroot/install/` can download it.
Manual use: `openhost-agent enroll --panel <url> --token <token>`, then `openhost-agent run`.

Agents connect to the panel's HTTPS endpoint directly. If you put a reverse proxy in front of the panel,
it must pass TLS through for gRPC (client certificates are checked by Kestrel).
