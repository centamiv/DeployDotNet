# DeployDotNet

**DeployDotNet** is a command-line tool with an interactive menu that puts **ASP.NET Core and Blazor**
applications (.NET 10 and .NET 11) online on an **Ubuntu VPS**. It does three things:

1. **Server provisioning**: installs and configures everything needed (nginx, .NET SDK, firewall,
   certbot, automatic security updates).
2. **Services**: installs and uninstalls PostgreSQL, MariaDB, SQL Server and Redis, with a choice of version.
3. **Site management**: adds, updates and removes applications, each with its own system user,
   systemd service, nginx virtual host, HTTPS certificate, database and secrets.

It works entirely remotely: you run it on your computer (Windows or Mac), it connects to the VPS over SSH
and does the work. The VPS downloads the sources from GitHub and builds the application itself, so your
computer needs neither the app's code nor the .NET SDK.

The configuration follows Microsoft's guide
[*Host ASP.NET Core on Linux with Nginx*](https://learn.microsoft.com/aspnet/core/host-and-deploy/linux-nginx),
plus release-based deploys with a health check and automatic rollback.

---

## Contents

- [How it works](#how-it-works)
- [Requirements](#requirements)
- [Installation](#installation)
- [Getting started, step by step](#getting-started-step-by-step)
- [The menus](#the-menus)
- [Databases and Redis](#databases-and-redis)
- [Preparing the application](#preparing-the-application)
- [Secrets and environment variables](#secrets-and-environment-variables)
- [HTTPS and DNS](#https-and-dns)
- [Deploy and rollback](#deploy-and-rollback)
- [Exporting, restoring and moving sites](#exporting-restoring-and-moving-sites)
- [Server layout](#server-layout)
- [Security](#security)
- [Troubleshooting](#troubleshooting)
- [Current limitations](#current-limitations)
- [Development](#development)
- [Publishing a new version](#publishing-a-new-version)

---

## How it works

```
 Your computer                            Ubuntu VPS
┌──────────────────┐    SSH (key)     ┌──────────────────────────────────────────────┐
│  deploydotnet    │ ───────────────▶ │  user "ubuntu" (sudo)                        │
│  (menu)          │                  │    │ git clone / pull ◀──── GitHub           │
│                  │                  │    │ dotnet publish                          │
│  ~/.config/      │                  │    ▼                                         │
│   deploydotnet/  │                  │  /var/www/<site>/releases/<date>-<commit>    │
│   config.json    │                  │                                              │
└──────────────────┘                  │  Internet ─▶ nginx :80/:443 ─▶ Kestrel       │
                                      │              (TLS, WebSocket)  127.0.0.1:5000│
                                      │                                systemd       │
                                      │                                user dd-<site>│
                                      └──────────────────────────────────────────────┘
```

- **On your computer** the tool stores only the server profiles (host, user, key, host key fingerprint).
- **On the VPS** lives everything else, including the description of each site (`/etc/deploydotnet/sites/*.json`).
  The server is the source of truth: you can manage the same sites from several computers.
- Every privileged operation is a bash script that the tool uploads over SFTP to a private temporary
  file, runs with `sudo` and deletes. The scripts are in [`src/DeployDotNet/Scripts`](src/DeployDotNet/Scripts):
  read them to know exactly what is done on the server.
- Kestrel, the ASP.NET Core web server, listens on `127.0.0.1` only. From outside only nginx is reachable:
  it acts as reverse proxy, handles HTTPS and also forwards the WebSocket connections of Blazor Server and SignalR.

---

## Requirements

**On your computer**
- Windows 10/11 x64 or macOS on Apple Silicon (M1 and later).
- A private SSH key (e.g. `~/.ssh/id_ed25519`) authorized on the VPS.
- Nothing else: the release executable is self-contained and does not need .NET installed.

**On the VPS**
- Ubuntu 22.04 or later (tested on Ubuntu 26.04 LTS).
- A user reachable over SSH with your key and with `sudo` rights (with or without password).
  On Ubuntu cloud images this is usually `ubuntu`, with passwordless sudo.
- For private repositories, the ability to add a *deploy key* to the GitHub repository (see below).
- Ports 22, 80 and 443 reachable. If the provider has an external firewall, open them there too.

**VPS access to GitHub**

The VPS clones and updates the repository by itself:

- **Public repository**: use the HTTPS URL (`https://github.com/org/repo.git`), nothing else is needed.
- **Private repository**: use the SSH URL (`git@github.com:org/repo.git` or
  `ssh://git@github.com/org/repo.git`). The tool generates on the server a **deploy key dedicated to each
  site** and shows it to you while creating the site: you add it to the repository on GitHub and the tool
  checks access before going on (details in [Deploy keys](#deploy-keys)). GitHub accepts each public key on
  one repository only, which is why every site has its own.

---

## Installation

### From a release (recommended)

Download the zip for your system from the repository's *Releases* page:

| System | File |
| --- | --- |
| Windows x64 | `deploydotnet-<version>-win-x64.zip` |
| macOS Apple Silicon | `deploydotnet-<version>-osx-arm64.zip` |

Every release includes `SHA256SUMS.txt` to verify the files.

**Windows**: extract the zip and run `deploydotnet.exe` from Windows Terminal or PowerShell.
On first launch SmartScreen may warn that the app is not recognized: *More info* → *Run anyway*.

**macOS**: extract the zip and run it from Terminal:
```bash
cd ~/Downloads/deploydotnet-*-osx-arm64
xattr -dr com.apple.quarantine deploydotnet   # the executable is not notarized by Apple
./deploydotnet
```
To have it always available, move it to `/usr/local/bin`.

### From source

You need the .NET 10 SDK.
```bash
git clone <this-repository>
cd DeployDotNet
dotnet run --project src/DeployDotNet
```

### Command-line options

```text
deploydotnet             starts the interactive menu
deploydotnet --version   shows the version
deploydotnet --help      shows the help and the configuration path
```

---

## Getting started, step by step

### 1. Add the server

Start the tool and choose **+ Add server**:

| Field | Example | Notes |
| --- | --- | --- |
| Name | `production` | local label of your choice |
| Host or IP | `203.0.113.10` | |
| SSH port | `22` | |
| User | `ubuntu` | must have `sudo` |
| Private key | `~/.ssh/id_ed25519` | on Windows `~` is your user folder |

Passphrase-protected keys are supported: the passphrase is asked when connecting.
The SSH agent is not used.

### 2. Connect and verify the host key

When you select the server for the first time, the tool shows the SHA256 fingerprint of its host key and
asks whether you trust it. You can check it from the provider's web console with:
```bash
ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub
```
Once accepted, the fingerprint is saved in the profile. If it changes later, the connection is refused
(man-in-the-middle protection). If sudo needs a password, the tool asks for it once: it keeps it in
memory only and never saves it.

### 3. Provision the server

From the main menu choose **Provision server** and select the .NET SDKs to install (10.0, 11.0 or both).
At the end the tool asks whether you want to install a database or Redis right away: you can also do it
later, from the **Services** menu or while creating a site (see [Databases and Redis](#databases-and-redis)).

Provisioning can be repeated at any time without harm: the same command updates and repairs.
Details in [`provision-server.sh`](src/DeployDotNet/Scripts/provision-server.sh):

- base packages, nginx, git, certbot, `unattended-upgrades` for security patches (including .NET ones);
- .NET SDK from apt: the Ubuntu archive first, then the official `dotnet/backports` PPA if the channel is not there;
- `ufw` firewall: SSH, HTTP and HTTPS only;
- nginx: removal of the default site, WebSocket upgrade map, "catch-all" virtual host that drops
  requests for unconfigured domains;
- GitHub host key registered for the SSH user.

### 4. Add a site

Choose **Add site**, then **Set up a new site** and answer the questions (**Restore from an export file**
recreates previously exported sites instead: see
[Exporting, restoring and moving sites](#exporting-restoring-and-moving-sites)):

| Question | Example | Notes |
| --- | --- | --- |
| Site name | `shop` | 3-30 characters, lowercase letters, digits and `-`. Becomes user `dd-shop`, service `dd-shop.service`, folder `/var/www/shop` |
| Domains | `shop.example.com www.shop.example.com` | separated by spaces or commas |
| Repository | `git@github.com:org/shop.git` | SSH (`git@…`, `ssh://…`) or HTTPS |
| Branch | `main` | |
| .csproj path | `src/Shop.Web/Shop.Web.csproj` | relative to the repository root, the web project to publish |
| .NET SDK | `10.0` | must be installed by provisioning |
| `ASPNETCORE_ENVIRONMENT` | `Production` | |
| Database | `PostgreSQL 18.7` / `None` | lists the databases installed on the server; the others can be installed on the spot, choosing the version |
| Redis | yes / no | adds the `ConnectionStrings:Redis` connection string; installs Redis if it is missing |
| HTTPS | yes | asks for an email and for acceptance of the Let's Encrypt terms |

After the summary and your confirmation, if the repository uses SSH the tool generates the site's deploy
key, shows it with a link to the repository's *Deploy keys* page and waits for you to add it: **verify
access** checks that the server can read the repository and that the branch exists. If you cancel, the key
is deleted and the site is not created. Then the tool:
1. creates the database and its user with a random password and stores the connection string among the
   secrets (and the Redis one, if requested);
2. creates the system user and the folders, and clones the repository;
3. builds (`dotnet publish -c Release`) and creates the first release;
4. writes the systemd service, starts the app and checks that it responds;
5. writes the nginx virtual host;
6. if requested, checks DNS and obtains the HTTPS certificate.

If something goes wrong (e.g. a wrong `.csproj` path), the site stays registered: fix it from
**Manage site → Settings** and run **Deploy** again, which also completes the steps left behind
(nginx, HTTPS).

---

## The menus

### Main menu

| Item | What it does |
| --- | --- |
| List sites | table with domains, branch, .NET, port, database, HTTPS state, active release, last deploy |
| Add site | the wizard described above, or a restore from a file |
| Manage site | the site management submenu (below) |
| Remove site | deletes service, nginx configuration, files and user; asks whether to delete the database and certificate too; to be safe, you have to type the site name |
| Export sites to a file | saves the configuration of the chosen sites to a JSON file (see [Exporting, restoring and moving sites](#exporting-restoring-and-moving-sites)) |
| Restore / import sites from a file | recreates on this server the chosen sites of an export file |
| Services | installs and uninstalls PostgreSQL, MariaDB, SQL Server and Redis (see below) |
| Provision server | installs / updates the base software |
| Server status | operating system, uptime, disk, RAM, nginx and .NET versions, database and Redis state |
| Switch server / Disconnect | goes back to the server choice |

### Manage site

| Item | What it does |
| --- | --- |
| Deploy the latest version | `git pull` of the branch, `dotnet publish`, new release, restart, health check, automatic rollback if it fails |
| Roll back to a previous release | reactivates one of the kept releases |
| Restart service | `systemctl restart` |
| Status and logs | `systemctl status` and the last lines of `journalctl` |
| Environment variables / secrets | adds, changes and removes variables; saves and restarts |
| Settings | `.csproj` project (chosen from those in the repository), .NET channel, `ASPNETCORE_ENVIRONMENT`, persistent folders, health check path, number of releases to keep |
| Domains | adds, changes or removes the site's domains: rewrites nginx and, if the site already has a certificate, checks DNS and renews it for the new domains |
| Change branch | changes the branch to deploy from |
| GitHub deploy key | shows the site's public key, verifies access to the repository, regenerates it (see [Deploy keys](#deploy-keys)) |
| Enable / renew HTTPS | checks DNS and requests the certificate from Let's Encrypt |
| Regenerate configuration | rewrites the systemd service and nginx from the current templates and restarts (useful after updating the tool) |
| Export configuration to a file | saves the site's configuration to a JSON file, to restore or move it |

### Deploy keys

Every site with an SSH repository has its own ed25519 key, generated on the server:

- it is in `~/.ssh/deploydotnet/<site>_ed25519` of the SSH user, the user that runs `git`;
- the site's clone uses it through `core.sshCommand` (with `IdentitiesOnly`), so no other key of the
  server is tried for that repository;
- on GitHub it goes in the repository's *Settings → Deploy keys*, **without** "Allow write access";
- it is deleted when you remove the site (remember to remove it from GitHub too).

From **Manage site → GitHub deploy key** you can:

- **see the public key** and its fingerprint, to find it on GitHub;
- **verify access** to the repository;
- **regenerate it**: the tool creates a new key, shows it to you and activates it only after checking that
  it works. Until then the site keeps using the old one, which you can then remove from GitHub.
  If you stop half-way, deploys keep working.

Sites created by earlier versions use the general SSH key of the server's user. The same menu item offers
to generate a dedicated key, which replaces the general one only after the check.

---

## Databases and Redis

The **Services** menu shows a table with every service: state, installed version, package source and the
sites that use it. From there you can install or uninstall one.

### Available versions (Ubuntu 26.04)

When a version is in the Ubuntu archive it is taken from there, because it gets security patches
automatically through `unattended-upgrades`. The others come from the vendor's official repository, added
on the spot and removed on uninstall.

| Service | Versions | Source |
| --- | --- | --- |
| PostgreSQL | **18** (recommended), 19, 17, 16, 15 | 18: Ubuntu archive; the others: [PGDG](https://wiki.postgresql.org/wiki/Apt) |
| MariaDB | **11.8 LTS** (recommended), 12.3 LTS, 13.1 rolling | 11.8: Ubuntu archive; the others: official `deb.mariadb.org` mirrors |
| SQL Server | 2025 (17.x), Express, Developer, Standard, Enterprise editions | Microsoft repository; on 26.04 the `mssql-server-preview` channel |
| Redis | **8.0** (recommended), latest 8.x | 8.0: Ubuntu archive; the other: `packages.redis.io` |

Versions from external repositories do **not** update by themselves: for patches use `sudo apt upgrade`
on the server. They only get minor updates of the chosen version (PostgreSQL 17 stays 17, MariaDB 12.3
stays 12.3); Redis from `packages.redis.io` instead follows the latest published version.

### What the tool configures

- **All services listen on localhost only** (besides the firewall, which blocks their ports anyway).
- **PostgreSQL / MariaDB**: local admin authentication as root (`sudo -u postgres psql`,
  `sudo mariadb`). Every site gets its own database and user with a random password.
- **SQL Server**:
  - the `sa` password is generated and saved in `/etc/deploydotnet/secrets/sqlserver.env` (root only);
  - for every site the tool creates a login with the `db_owner` role on its database;
  - during installation it asks for the edition, the maximum memory (default: half the RAM, minimum
    2 GB) and acceptance of the Microsoft license;
  - it also installs `sqlcmd` (`/opt/mssql-tools18/bin/sqlcmd`).
  > **Warning**: for Ubuntu 26.04 Microsoft publishes SQL Server 2025 only in the preview channel
  > (`packages.microsoft.com/ubuntu/26.04/mssql-server-preview`): same 17.x version, but 26.04 support is
  > not certified for production yet. The tool picks the best channel available by itself: the 2025 one for
  > the server's Ubuntu version, if it exists (Microsoft will publish it on certification); otherwise the
  > preview one; otherwise the 24.04 packages. It always installs a 17.x build and holds it with an apt
  > pin, so the preview channel does not bring a later preview version. For important data, while support
  > is in preview, consider PostgreSQL or an Ubuntu 24.04 server.
  > Express is free also in production (up to 50 GB per database); **Developer must not be used in
  > production**; Standard and Enterprise require a license.
- **Redis**:
  - generated password (`requirepass`), saved in `/etc/deploydotnet/secrets/redis.env`;
  - maximum memory of your choice (default 256 MB): above the limit it evicts the least recently used keys
    (`allkeys-lru`), which suits a cache. `0` means no limit;
  - the tool's settings are in `/etc/redis/deploydotnet.conf`, included at the end of `redis.conf`.

### Uninstalling and changing version

- A service used by a site cannot be uninstalled: remove the site (with its database) first.
- On uninstall the tool asks whether to delete **data and configuration** too:
  - **yes**: deletes everything (databases, configuration files, saved passwords). This cannot be undone;
  - **no**: deletes only the programs. Reinstalling the same version finds data and passwords again.
- To change version: uninstall and reinstall. The tool does **not migrate data** between major versions
  (e.g. PostgreSQL 17 → 18). If you need it, take a dump first (`pg_dump`, `mariadb-dump`) and restore it
  afterwards.
- If an installation fails, the repositories just added are removed, so `apt` stays clean.

---

## Preparing the application

In most cases an ASP.NET Core or Blazor app works without changes. The tool sets these variables on the
service:

| Variable | Value | Effect |
| --- | --- | --- |
| `ASPNETCORE_URLS` | `http://127.0.0.1:<port>` | internal port assigned by the tool (from 5000 up) |
| `ASPNETCORE_ENVIRONMENT` | `Production` (configurable) | loads `appsettings.Production.json` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` | the app sees the real client IP and scheme (`https`), with no extra code |
| `ASPNETCORE_HTTPS_PORT` | `443` | only with HTTPS enabled, for `UseHttpsRedirection` |
| `DEPLOY_SHARED_PATH` | `/var/www/<site>/shared` | writable folder that persists across deploys |

Things to watch out for:

- **Don't pin Kestrel's ports** in `appsettings.json` (`Kestrel:Endpoints` section) or with `UseUrls`
  in code: they would override `ASPNETCORE_URLS` and nginx would not find the app.
- **Writable files**: the app's files are read-only for the service (protection in case of compromise),
  and every deploy creates a new release folder. Two ways to keep uploads, SQLite databases and caches:
  - **Persistent folders** (no code changes): list the folders the app writes to, relative to the app
    (e.g. `App_Data`, `wwwroot/uploads`), when adding the site or in **Settings**. At every deploy each one
    becomes a link to the same folder in `/var/www/<site>/shared`, writable by the service. The first time,
    whatever the publish put in that folder (e.g. a seed database) is copied into `shared/`; after that
    `shared/` is kept as is and the published copy is ignored. Removing a folder from the list leaves its
    data in `shared/`. Changes take effect with the next deploy.
  - **`DEPLOY_SHARED_PATH`** in code:
    ```csharp
    var dataDir = Environment.GetEnvironmentVariable("DEPLOY_SHARED_PATH") ?? builder.Environment.ContentRootPath;
    ```
- **Data Protection keys** (authentication cookies, antiforgery): they are saved automatically in the
  service's HOME (`/var/lib/deploydotnet/<site>`) and survive deploys and restarts. No configuration needed.
- **Database**: the connection string arrives as `ConnectionStrings:DefaultConnection`:
  ```csharp
  builder.Services.AddDbContext<AppDb>(o =>
      o.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));   // PostgreSQL
  // MariaDB (Pomelo): o.UseMySql(cs, ServerVersion.AutoDetect(cs))
  // SQL Server:      o.UseSqlServer(cs)   (Server=127.0.0.1,1433;...;TrustServerCertificate=True)
  ```
- **Redis**: if you connected it, the connection string arrives as `ConnectionStrings:Redis`
  (`localhost:6379,password=...`):
  ```csharp
  builder.Services.AddStackExchangeRedisCache(o =>
      o.Configuration = builder.Configuration.GetConnectionString("Redis"));
  ```
  Redis is shared by the server's sites: if several sites use it, give each one a prefix
  (`o.InstanceName = "shop:"`).
- **EF Core migrations**: the tool does not run them. The simplest way is to apply them at startup:
  ```csharp
  using (var scope = app.Services.CreateScope())
      scope.ServiceProvider.GetRequiredService<AppDb>().Database.Migrate();
  ```
- **Health check**: after every deploy the tool requests `http://127.0.0.1:<port>/` (configurable) and
  considers the app healthy if it answers within 30 seconds with an HTTP status below 500. If you use
  `app.MapHealthChecks("/health")`, set `/health` in the site's Settings.
- **Logs**: everything the app writes to the console ends up in journald (**Status and logs** in the menu,
  or `journalctl -u dd-<site> -f` on the server).
- **Blazor Server / Interactive Server**: WebSockets and long-lived connections are already handled by nginx.
- **Several projects in the repository**: point to the web project. Referenced projects (e.g. the
  `*.Client` of Blazor WebAssembly/Auto) are published with it.
- **SDK**: if the repository has no `global.json`, the tool creates a temporary one that pins the latest
  installed SDK of the chosen channel. If the repository has one, it is respected: when it asks for an SDK
  the server lacks (apt only ships the 1xx feature band, e.g. `10.0.1xx`, while Visual Studio and the
  Microsoft installers often pin `10.0.4xx`), the tool installs that exact version with Microsoft's
  `dotnet-install.sh` in `/opt/deploydotnet/dotnet` and builds with it. If that version does not exist it
  takes the newest SDK of the same feature band. That SDK is used for builds only: the app keeps running on
  the runtime installed by apt, which is updated with the system.

---

## Secrets and environment variables

From **Manage site → Environment variables / secrets**.

You can write the key as the app reads it, with `:` for sections: `Smtp:Password` is saved as
`Smtp__Password`. Environment variables on Linux don't allow `:`, and ASP.NET Core maps `__` back to `:`.
In the app you read it as usual:

```csharp
builder.Configuration["Smtp:Password"];
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
```

- Values are typed without being shown on screen; the table shows only the first two characters.
- Environment variables take precedence over `appsettings*.json`: keep the non-secret settings in the
  repository and put only the secrets on the server.
- **Save and restart** writes the file and restarts the service, which reads the new values.
- Secrets are stored in `/etc/deploydotnet/env/<site>.env`, readable by root only, and systemd passes them
  to the process at startup. They never end up in the repository or among the release files.
- The key must match exactly what the app reads: a typo (`Smpt` instead of `Smtp`) is silently ignored.
  The "Key in the app" column helps you check.

---

## HTTPS and DNS

The certificate is issued by Let's Encrypt through certbot and renews by itself (certbot's timer, with an
nginx reload on every renewal). TLS is configured by the tool in the virtual host (TLS 1.2/1.3, HTTP/2,
redirect from HTTP to HTTPS).

Before calling certbot the tool checks that **every domain has an A or AAAA record pointing to this
server**. Let's Encrypt allows only 5 failed validations per hour per domain, so it's best not to waste
them. If the check fails, the message says what is missing and which IPs to use.

Records to create at your DNS provider (e.g. OVH, Cloudflare...):

| Name | Type | Value |
| --- | --- | --- |
| `@` (main domain) | A | the VPS's IPv4 |
| `@` | AAAA | the VPS's IPv6 (optional) |
| `www` | CNAME | the main domain, or A/AAAA as above |

- If an AAAA record exists, it must point to the VPS: Let's Encrypt tries IPv6 first.
- Every name you want to serve (e.g. `www`) must be among the site's domains: you can add it from
  **Manage site → Domains**, which also renews the certificate.
- With Cloudflare in proxy mode (orange cloud) the check sees Cloudflare's IPs and stops: turn the proxy
  off while the certificate is issued.

If the certificate is not issued while the site is created, the site is still online over HTTP.
Once DNS is fixed, use **Manage site → Enable / renew HTTPS**.

---

## Deploy and rollback

Every deploy creates a new folder `releases/<UTC date>-<commit>` and does not touch the running one:

1. `git fetch` and `reset --hard` on the configured branch, full cleanup of untracked files;
2. `dotnet publish -c Release` into a temporary folder;
3. move into `releases/`, read-only permissions for the service;
4. atomic switch of the `current` link to the new release and service restart;
5. health check for up to 30 seconds.

If the health check fails, the tool shows the last log lines, **points `current` back to the previous
release**, restarts and discards the broken release. The site stays up with the previous version.

The last 5 releases are kept (configurable). With **Rollback** you can reactivate one of them, for
example if a bug shows up after the deploy.

The restart means a few seconds of downtime: this is not a *zero-downtime* deploy.

---

## Exporting, restoring and moving sites

You can save the configuration of one or more sites to a JSON file on your computer and recreate them
later on the same server (for example after removing them) or on another server.

**Export**: from the site menu (**Export configuration to a file**) or from the main menu
(**Export sites to a file**, where you choose which sites to include). The file contains:

| In the file | Not in the file |
| --- | --- |
| name, domains, repository and branch, project, .NET channel, environment, persistent folders, health check, releases to keep | database data (move it with a dump), content of persistent folders (copy `/var/www/<site>/shared`) |
| database used with its name and user, use of Redis | passwords and connection strings of the database and Redis: they are recreated |
| HTTPS and Let's Encrypt email | deploy keys: each server generates new ones |
| environment variables and secrets, if you choose to include them | internal port, releases, certificates |

Environment variables are stored in the file **in clear text**. The file is created readable only by your
user (`0600`): keep it as you would keep passwords.

**Restore**: from the main menu (**Restore / import sites from a file**) or from **Add site → Restore
from an export file**. You enter the file (you can drag it into the terminal), the tool shows the sites it
contains and, if there is more than one, you choose which ones to restore. Then:

1. if the chosen sites need a database, Redis or a .NET SDK that the server lacks, it offers to install
   it; otherwise those sites are skipped;
2. if any site uses HTTPS, it asks you to accept the Let's Encrypt terms;
3. for each site it shows the summary and flags clashes with the sites already there: same name, same
   domains, same database. While there are clashes you can only change the name, domains or database, or
   skip the site;
4. for SSH repositories it generates the new deploy key and waits for you to add it on GitHub;
5. it creates the site like the wizard does, with the environment variables of the file;
6. at the end it shows the result for each site.

The database of a site restored **on the same server** is reused if it still exists (that is, if you did
not delete it when removing the site), with a new password; on another server it is created empty.

**Moving a site to another server**:

1. export the site and, if it has a database, dump its data;
2. connect to the new server and restore the site from the file;
3. import the dump into the new database;
4. point DNS to the new server and enable HTTPS from **Enable / renew HTTPS**;
5. remove the site from the old server and its old deploy key from GitHub.

---

## Server layout

| What | Where |
| --- | --- |
| Site descriptions (source of truth) | `/etc/deploydotnet/sites/<site>.json` |
| Secrets (root, 0600) | `/etc/deploydotnet/env/<site>.env` |
| Sources (owned by the SSH user) | `/var/www/<site>/src` |
| Releases (root:dd-<site>, read-only) | `/var/www/<site>/releases/<date>-<commit>` |
| Active release | `/var/www/<site>/current` → link to a release |
| Data the app can write (persistent folders included) | `/var/www/<site>/shared` |
| Service HOME (Data Protection keys) | `/var/lib/deploydotnet/<site>` |
| System user | `dd-<site>` (no shell) |
| Service | `/etc/systemd/system/dd-<site>.service` |
| nginx | `/etc/nginx/sites-available/<site>.conf` (+ link in `sites-enabled`) |
| Certificate | `/etc/letsencrypt/live/<site>/` |
| Site deploy key (owned by the SSH user, 0600) | `~/.ssh/deploydotnet/<site>_ed25519` |
| SDKs required by `global.json` and missing from apt (build only) | `/opt/deploydotnet/dotnet` |
| SQL Server and Redis admin passwords (root, 0600) | `/etc/deploydotnet/secrets/` |

The systemd and nginx files are generated by the tool: manual changes are overwritten by
**Regenerate configuration** and by some operations (e.g. HTTPS, domains).

Useful commands on the server:
```bash
systemctl status dd-<site>
journalctl -u dd-<site> -f
sudo nginx -t
sudo certbot certificates
```

---

## Security

- **Host key pinned** on the first connection: if it changes, the connection is refused.
- **sudo password** kept in memory only, sent to `sudo` through standard input and never on the command line.
- **Temporary scripts** uploaded with `0600` permissions before anything is written to them, deleted after running.
- **One system user per site**, with no shell and no write permission on the app's files.
- **systemd sandboxing** (`ProtectSystem=strict`, `NoNewPrivileges`, no capabilities, system call
  filter...): `systemd-analyze security dd-<site>` gives about 1.5 "OK".
  `MemoryDenyWriteExecute` is deliberately left out: it would stop the .NET JIT from working.
- **Kestrel on loopback only**, reachable only through nginx; a default virtual host drops unknown domains.
- **`ufw` firewall** with SSH, HTTP and HTTPS only; automatic security updates.
- **Random database passwords** (32 characters), kept only in the secrets file.
- **Databases and Redis on localhost only**; Redis with a password.
- **Export files** are created readable only by your user, since they can contain secrets.

---

## Troubleshooting

| Message / symptom | Cause and fix |
| --- | --- |
| The connection is refused because of a different host key | The server was reinstalled, or there is a security problem. Check the fingerprint from the provider's console, then remove and re-add the server profile. |
| `Password change required but no TTY available` | On cloud images the user's password may be expired. Log in once with `ssh user@host` from a terminal and change it. |
| `Could not obtain sudo privileges` | Wrong sudo password three times, or the user is not in the `sudo` group. |
| `The deploy key can access the repository. But the branch X does not exist` | The key is fine: the branch name is wrong (often `master` instead of `main`). While creating the site the tool lists the branches and lets you pick one; for an existing site use **Change branch**. |
| `A compatible .NET SDK was not found` / `The installed SDK still does not match global.json` | The repository's `global.json` asks for an SDK that cannot be installed (e.g. a version that was never released). Fix the version, or add `"rollForward": "latestFeature"` with a lower version such as `10.0.100`. |
| `Permission denied (publickey)` / `Repository access denied` | The deploy key is not among the repository's keys: check in **GitHub deploy key** that the fingerprint matches the one on GitHub and that the key was added to the right repository (not to your account). |
| `Read-only file system : '/var/www/<site>/releases/.../App_Data'` (or another folder) | The app writes inside its own folder. The tool names the folder and, from the site menu, offers to make it persistent and deploy again; otherwise add it in **Settings → Persistent folders**. |
| `Project not found: ...` | The `.csproj` path is wrong. The message lists those in the repository. Fix it from **Settings** and run **Deploy**. |
| `No X SDK installed` / `dotnet-sdk-X is not available` | Run **Provisioning** again selecting that channel. |
| `Health check failed` | The app does not start or does not answer within 30 seconds. The log lines shown give the reason (exception at startup, missing connection string, port pinned in `appsettings.json`...). The previous release stays active. |
| `DNS not ready for HTTPS` | The A/AAAA records are missing or point elsewhere: see [HTTPS and DNS](#https-and-dns). |
| `... is not installed: install it from Services` | The site uses a database (or Redis) that is not on the server: install it from the **Services** menu. |
| `The file contains invalid values` on restore | The file was edited by hand with values the tool does not accept (name, domains, paths, variables with line breaks...): the message names the site and the field. |
| `... is used by: <sites>` on uninstall | Remove those sites first, or keep the service installed. |
| The site answers 502 | The service is stopped or crashing: **Status and logs**. |
| The site does not answer at all | DNS not propagated yet, or a provider firewall blocking ports 80/443. |

---

## Current limitations

- The tool does not run database migrations (see [Preparing the application](#preparing-the-application)).
- No automatic database backups; site exports do not include their data.
- One version per service at a time; changing version does not migrate data.
- An existing site cannot be connected to a database or Redis from the menu yet: it is done at creation.
- SQL Server only on x86-64 (amd64) servers.
- Deploys restart the process: a few seconds of downtime.
- Ubuntu only (apt, ufw, systemd).

---

## Development

Code layout (`src/DeployDotNet`):

| Folder | Contents |
| --- | --- |
| `Models/` | server profile, site description, export file, local configuration |
| `Infrastructure/` | SSH/SFTP session with sudo handling (`RemoteHost`), script loading, configuration files |
| `Services/` | provisioning, services, site management (create/deploy/rollback/remove), site registry on the server, export/import |
| `Templates/` | generation of the systemd service and of the nginx virtual host |
| `Scripts/` | bash scripts run on the server (resources embedded in the executable) |
| `Ui/` | interactive menus (Spectre.Console) |

Libraries: [Spectre.Console](https://spectreconsole.net) for the menus, [SSH.NET](https://github.com/sshnet/SSH.NET)
for SSH and SFTP.

```bash
dotnet build                                   # build (warnings are errors)
dotnet run --project src/DeployDotNet          # run
dotnet publish src/DeployDotNet -c Release -r osx-arm64 -p:Version=1.3.0   # single executable
```

---

## Publishing a new version

Releases are automatic: the [`.github/workflows/release.yml`](.github/workflows/release.yml) workflow runs
when a version tag is pushed.

Before tagging, update [`CHANGELOG.md`](CHANGELOG.md) and `<Version>` in
[`DeployDotNet.csproj`](src/DeployDotNet/DeployDotNet.csproj) (the version of local builds), commit and push, then:

```bash
git tag v1.4.1
git push origin v1.4.1
```

The workflow:
1. builds a self-contained single executable for **Windows x64** (on a Linux runner) and for
   **macOS Apple Silicon** (on a macOS runner, because only there is the executable ad-hoc signed, as Apple Silicon requires);
2. sets the version from the tag (`v1.2.0` → `1.2.0`), shown by `deploydotnet --version`;
3. creates the zips `deploydotnet-1.2.0-win-x64.zip` and `deploydotnet-1.2.0-osx-arm64.zip`, each with the
   executable and this README, plus `SHA256SUMS.txt`;
4. publishes a GitHub Release with notes generated from the commits.

Tags with a suffix (e.g. `v1.5.0-beta.1`) become *pre-releases*. From the *Actions* tab → *Release* →
*Run workflow* you can produce the zips as artifacts without creating a release (version `0.0.0-ci.<number>`).
