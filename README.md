# DeployDotNet

**DeployDotNet** is a command-line tool with an interactive menu that puts **ASP.NET Core and Blazor**
(.NET 10 and .NET 11) and **Laravel PHP** (13.x on FrankenPHP) applications online on an **Ubuntu VPS**. It does three things:

1. **Server provisioning**: installs and configures everything needed (nginx, .NET SDK or PHP with FrankenPHP,
   firewall, certbot, automatic security updates).
2. **Services**: installs and uninstalls PostgreSQL, MariaDB, SQL Server and Redis, with a choice of version.
3. **Site management**: adds, updates and removes applications, each with its own system user,
   systemd services, nginx virtual host, HTTPS certificate, database and secrets.

It works entirely remotely: you run it on your computer (Windows or Mac), it connects to the VPS over SSH
and does the work. The VPS downloads the sources from GitHub and builds the application itself, so your
computer needs neither the app's code nor the .NET SDK or PHP.

For .NET the configuration follows Microsoft's guide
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
- [Password protection](#password-protection)
- [Several apps from one repository](#several-apps-from-one-repository)
- [Laravel PHP applications](#laravel-php-applications)
- [Secrets and environment variables](#secrets-and-environment-variables)
- [HTTPS and DNS](#https-and-dns)
- [Deploy and rollback](#deploy-and-rollback)
- [Exporting, restoring and moving sites](#exporting-restoring-and-moving-sites)
- [Backups](#backups)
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
│                  │                  │    │ dotnet publish / composer install       │
│  ~/.config/      │                  │    ▼                                         │
│   deploydotnet/  │                  │  /var/www/<site>/releases/<date>-<commit>    │
│   config.json    │                  │                                              │
└──────────────────┘                  │  Internet ─▶ nginx :80/:443 ─▶ Kestrel or    │
                                      │              (TLS, WebSocket)  FrankenPHP    │
                                      │                                127.0.0.1:5000│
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
- The app's web server (Kestrel for ASP.NET Core, FrankenPHP for Laravel) listens on `127.0.0.1` only. From outside only nginx is reachable:
  it acts as reverse proxy, handles HTTPS and also forwards the WebSocket connections of Blazor Server, SignalR and Reverb.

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

From the main menu choose **Provision server** and select what the server will host: .NET (SDK 10.0, 11.0 or
both), Laravel PHP (13.x, on PHP 8.5, 8.4 or 8.3), or both. You can add the other one later.
At the end the tool asks whether you want to install a database or Redis right away: you can also do it
later, from the **Services** menu or while creating a site (see [Databases and Redis](#databases-and-redis)).

Provisioning can be repeated at any time without harm: the same command updates and repairs.
Details in the `provision-*.sh` scripts in [`src/DeployDotNet/Scripts`](src/DeployDotNet/Scripts):

- base packages, nginx, git, certbot, `unattended-upgrades` for security patches (including .NET ones);
- .NET SDK from apt: the Ubuntu archive first, then the official `dotnet/backports` PPA if the channel is not there;
- for Laravel: PHP, FrankenPHP and the common extensions, Composer, Node.js
  (see [Laravel PHP applications](#laravel-php-applications));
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
| Type | .NET / Laravel PHP (13.x) | decides some of the next questions |
| Site name | `shop` | 3-30 characters, lowercase letters, digits and `-`. Becomes user `dd-shop`, service `dd-shop.service`, folder `/var/www/shop` |
| Domains | `shop.example.com www.shop.example.com` | separated by spaces or commas |
| Repository | `git@github.com:org/shop.git` | SSH (`git@…`, `ssh://…`) or HTTPS |
| Branch | `main` | |
| .csproj path (.NET) | `src/Shop.Web/Shop.Web.csproj` | relative to the repository root, the web project to publish |
| .NET SDK (.NET) | `10.0` | installed on the spot if missing |
| `ASPNETCORE_ENVIRONMENT` (.NET) | `Production` | |
| Laravel only | | app folder (`.` for the root), `APP_ENV`, name, classic or Octane mode, migrations, scheduler, queue workers or Horizon, Reverb and the rest |
| Database | `PostgreSQL 18.7` / `None` | lists the databases installed on the server; the others can be installed on the spot, choosing the version |
| Redis | yes / no | adds the `ConnectionStrings:Redis` connection string (`REDIS_*` for Laravel); installs Redis if it is missing |
| Password protection | no | username, password (or a generated one) and paths to leave open |
| HTTPS | yes | asks for an email and for acceptance of the Let's Encrypt terms |

After the summary and your confirmation, if the repository uses SSH the tool generates the site's deploy
key, shows it with a link to the repository's *Deploy keys* page and waits for you to add it: **verify
access** checks that the server can read the repository and that the branch exists. If you cancel, the key
is deleted and the site is not created. Then the tool:
1. creates the database and its user with a random password and stores the connection string among the
   secrets (and the Redis one, if requested);
2. creates the system user and the folders, and clones the repository;
3. builds (`dotnet publish -c Release`, or Composer and the assets for Laravel) and creates the first release;
4. writes the systemd services, starts the app and checks that it responds;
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
| List sites | table with domains, branch, type and version, port, database, HTTPS state, active release, last deploy |
| Add site | the wizard described above, or a restore from a file |
| Manage site | the site management submenu (below) |
| Remove site | deletes services, nginx configuration, files and user; for Laravel, also its keys in Redis (sessions, cache, queued jobs); asks whether to delete the database and certificate too; to be safe, you have to type the site name |
| Export sites to a file | saves the configuration of the chosen sites to a JSON file (see [Exporting, restoring and moving sites](#exporting-restoring-and-moving-sites)) |
| Restore / import sites from a file | recreates on this server the chosen sites of an export file |
| Backups | daily encrypted backups of databases and files to another place, verification and restore (see [Backups](#backups)) |
| Services | installs and uninstalls PostgreSQL, MariaDB, SQL Server and Redis (see below) |
| Provision server | installs / updates the base software, .NET and PHP |
| Server status | operating system, uptime, disk, RAM, nginx, .NET and PHP versions, database and Redis state |
| Switch server / Disconnect | goes back to the server choice |

### Manage site

| Item | What it does |
| --- | --- |
| Deploy the latest version | `git pull` of the branch, build, new release, restart, health check, automatic rollback if it fails |
| Roll back to a previous release | reactivates one of the kept releases |
| Restart | restarts the site and all its processes |
| Status and logs | `systemctl status` and the last lines of `journalctl`, for all processes or one |
| Processes (Laravel) | queues, scheduler, Horizon, Reverb, SSR, Pulse, Nightwatch and other artisan processes |
| Seed the database (Laravel) | runs all the seeders, one of them, or starts over (`migrate:fresh --seed`, after typing the site name) |
| Run an artisan command (Laravel) | runs it in the active release |
| Environment variables / secrets | adds, changes and removes variables; saves and restarts |
| Upload a local folder | copies a folder of your computer, subfolders included, into the site's persistent files (see [Uploading files](#uploading-files)) |
| Settings | `.csproj` project (chosen from those in the repository), .NET channel, `ASPNETCORE_ENVIRONMENT`; for Laravel the app folder, `APP_ENV`, server mode, migrations and Composer dev packages; persistent folders, health check path, number of releases to keep |
| Domains | adds, changes or removes the site's domains: rewrites nginx and, if the site already has a certificate, checks DNS and renews it for the new domains |
| Password protection | puts a username and password in front of the site, changes them, or takes them away (see [Password protection](#password-protection)) |
| Change branch | changes the branch to deploy from |
| GitHub deploy key | shows the site's public key, verifies access to the repository, regenerates it (see [Deploy keys](#deploy-keys)) |
| Enable / renew HTTPS | checks DNS and requests the certificate from Let's Encrypt |
| Regenerate configuration | rewrites the systemd service and nginx from the current templates and restarts (useful after updating the tool) |
| Export configuration to a file | saves the site's configuration to a JSON file, to restore or move it |

### Uploading files

**Manage site → Upload a local folder** copies files that are not in the repository, such as images for a seeder
or existing uploads, from your computer to the server:

- the **content** of the local folder goes to the destination you choose, relative to the app, and lands in
  `/var/www/<site>/shared/<destination>`: no deploy is needed, and the files survive the next ones;
- if the destination is in a persistent folder (`storage` for Laravel, or those in **Settings**), the app also
  finds the files at that path inside its own folder; otherwise only at the full path above;
- for Laravel the proposed destination is `storage/app/private/<folder>`, which the code reads with
  `storage_path('app/private/<folder>')`. Files in `storage/app/public` can be downloaded by anyone;
- files with the same name are replaced or kept, as you choose; other files on the server are never deleted;
- the files belong to the site's user. Symbolic links, `.DS_Store`, `Thumbs.db` and `desktop.ini` are skipped.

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
    (`allkeys-lru`), which suits a cache; if you choose "cache and queues", only keys with an expiry (`volatile-lru`), so queued
    jobs are never lost. `0` means no limit;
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

This section is about .NET; for PHP see [Laravel PHP applications](#laravel-php-applications).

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

## Password protection

Any site, .NET or Laravel, can ask for a username and password before showing anything: useful for staging. Turn it on
when adding the site or from **Manage site** → **Password protection**; it takes effect at once, without a restart.

- nginx asks for them (HTTP basic authentication), so the app needs no changes and its own login still works as before.
- Use it with HTTPS: without it the password travels in clear text.
- The server keeps only the hash, in `/etc/deploydotnet/access/<site>`: a lost password can only be replaced.
- **Open paths** stay reachable by everyone, with everything below them: list there webhooks (`/stripe/webhook`) and
  APIs whose clients send their own `Authorization` header, which cannot carry two credentials.
- Reverb connections stay open: they need the app's key, and private channels its login.
- Deploys and health checks are not affected: they reach the app from inside the server.
- An export holds the username and the open paths, not the password: restoring asks for a new one.

## Several apps from one repository

Each site deploys one app: its *project* (.NET) or *app folder* (Laravel). For a second app of the same repository add
another site with the same repository URL, its own domain and its own folder, e.g. `apps/web` and `apps/admin`. With a
private repository each site has its own deploy key: add both on GitHub. A push is deployed site by site.

If the second app works on the **same data** (a back office next to the public site), choose the first site when the
wizard asks *"Does it use the data of another site?"* (asked when a deployed site of the same type exists). It then gets:

- the same database, with the same credentials;
- for Laravel, the same `APP_KEY`, so encrypted columns can be read, and the same `storage/app` (uploads). Sessions, logs
  and cache stay separate;
- the same system user, so the two apps are not isolated from each other;
- for Laravel, no migrations, scheduler or queue workers unless you ask for them: normally the first app runs them.
  Without workers its jobs run at once (`QUEUE_CONNECTION=sync`).

The first site cannot be removed while another uses its data. Removing the second one leaves database and files in place.
The key is copied when the site is created: if you change `APP_KEY` later, change it in both.

## Laravel PHP applications

DeployDotNet supports **Laravel PHP (13.x)**, served by [FrankenPHP](https://frankenphp.dev) running as a systemd
service behind nginx. PHP comes from FrankenPHP's official packages (`pkg.henderkes.com`), Composer from
getcomposer.org (checksum verified), Node.js 24 from NodeSource.

### What the repository needs

- the app may be in a subfolder of a monorepo: set the app folder; local packages (Composer `path` repositories) are
  copied into the release
- PostgreSQL extensions that only an administrator can create, such as PostGIS, listed in **Settings** →
  *PostgreSQL extensions* (see [What the app needs from the server](#what-the-app-needs-from-the-server)). A first
  deploy that fails for a missing one leaves the site registered: add it there and deploy again
- `composer.lock` committed, and the lock file of your JavaScript package manager if you use one
  (npm, pnpm, Yarn and Bun are recognized).
- The packages of the features you turn on (`laravel/horizon`, `laravel/reverb`...), already installed and
  configured with their own install command. If one is missing the deploy stops before touching the site.
- No `.env`: the variables live on the server, and a committed `.env` is left out of the release.

### What a deploy does

1. `composer install --no-dev` and, if `package.json` has a `build` script, the asset build (`build:ssr` too with Inertia SSR);
2. a new release, with `storage` linked to `/var/www/<site>/shared/storage` and `public/storage` in place;
3. `php artisan migrate --force` (can be turned off in **Settings**) and `php artisan optimize`, as the
   site's user. If one fails the release is discarded and the site is not touched;
4. switch, restart of FrankenPHP, health check on `/up`, then restart of the other processes.

If the health check fails the previous release comes back, but **migrations are not rolled back**: keep
them compatible with the previous version of the code.

### What the app needs from the server

Three settings of the site (**Manage site → Settings**) replace the commands you would otherwise run on the server:

| Setting | Example | What it does |
| --- | --- | --- |
| Ubuntu packages | `ffmpeg` | installed with apt at every deploy, if missing |
| PostgreSQL extensions (PostgreSQL sites) | `postgis` | created in the site's database at every deploy, before the migrations; installs the package of `postgis` and `vector` too |
| Largest upload | `510` | raises nginx's `client_max_body_size` and, for Laravel, this site's `upload_max_filesize` and `post_max_size` |

Deploys repeat them without harm. Removing an entry uninstalls and drops nothing. They are saved with the site, so an
export restores them on another server.

### Processes

Every long-running process is a systemd service of its own, with the same sandbox as the web one; no
Supervisor or cron is needed. Turn them on when adding the site or from **Manage site → Processes**.

| Process | Service | Command |
| --- | --- | --- |
| Web server | `dd-<site>` | FrankenPHP in classic mode, or `octane:frankenphp` |
| Scheduler | `dd-<site>.scheduler` | `schedule:work` |
| Queue workers | `dd-<site>.queue-<name>` | `queue:work`, with queues, connection, number of processes, attempts, timeout and memory of your choice |
| Horizon | `dd-<site>.horizon` | `horizon` (needs Redis) |
| WebSockets | `dd-<site>.reverb` | `reverb:start` |
| Inertia SSR | `dd-<site>.ssr` | `inertia:start-ssr` |
| Pulse | `dd-<site>.pulse-check`, `.pulse-work` | `pulse:check`, and `pulse:work` with Redis ingest |
| Nightwatch | `dd-<site>.nightwatch` | `nightwatch:agent` (needs `NIGHTWATCH_TOKEN`) |
| Anything else | `dd-<site>.custom-<name>` | any artisan command that keeps running |

With more than one process the services are numbered: `dd-<site>.queue-default@1`, `@2`...

- **Classic or Octane**: classic mode starts the app from scratch at every request and works with any code.
  Octane keeps it in memory: faster, but the code must not leave state behind between requests.
  FrankenPHP's Mercure hub is available in Octane mode only, once configured in `config/octane.php`.
- **Queue timeout**: keep it below `retry_after` in `config/queue.php` (90 seconds by default), or long jobs run twice.
- **Horizon and Redis**: a Redis installed as "cache only" may evict queued jobs when it is full. Choose
  "cache and queues" when installing it; for one already installed the tool offers the change when you turn Horizon on.
  If you set `QUEUE_CONNECTION=redis` by hand, check `maxmemory-policy` in `/etc/redis/deploydotnet.conf`.
- **Reverb**: browsers connect to the site's own domain (`wss://<domain>/app/<key>`) and the app
  publishes its events to the same address, so the domain must resolve on the server too. nginx passes on only
  WebSocket connections and Reverb's signed API. Credentials are generated by the tool. The address is compiled into the assets
  through the `VITE_REVERB_*` variables, so changing the main domain or HTTPS takes a new deploy: the tool offers it.
- **Inertia SSR**: the port (13714) is written in the app's code: two SSR sites on the same server need two different ports.

**Seed the database**, in the site menu, is meant above all for staging. The seeders run on request, never during a
deploy. Those that use factories need Faker, normally a dev package: turn on **Settings** → *Composer dev packages*
and deploy first. Mind that demo accounts with a known password can be used by anyone who reaches the site:
consider [Password protection](#password-protection).

**Run an artisan command**, in the same menu, runs one in the active release with the site's variables
(`queue:retry all`, `down`, `cache:clear`...). It cannot ask questions, so interactive commands such as `tinker` don't work.

### Variables

Set the same variables as in your `.env` from **Environment variables / secrets**. The tool provides:

- `APP_KEY`, generated once. **Moving an existing app?** Replace it with the old one, or encrypted data cannot be read;
- `DB_*` and `REDIS_*` for the services chosen at creation. Without a database the app uses SQLite in
  `/var/www/<site>/shared/database/database.sqlite`;
- `APP_ENV`, `APP_DEBUG=false`, `APP_URL`, `LOG_CHANNEL=stderr` (logs go to journald), cache and Redis
  prefixes that keep sites apart, and what the processes need. They are marked *automatic*: add a variable with the same name to replace one.

`VITE_*` variables end up in public JavaScript: never put secrets in them. For private Composer packages set
`COMPOSER_AUTH` (JSON): only the build sees it.

### Good to know

- **One PHP version per server** (8.5, 8.4 or 8.3), shared by all its Laravel sites. Switching it from
  **Provision server** moves and restarts them all.
- PHP, FrankenPHP and Node.js do **not** update by themselves: run **Provision server** again, or `sudo apt upgrade`
  and then restart the sites.
- Your own PHP settings go in `/etc/php-zts/conf.d/99-local.ini`. Uploads are limited to 30 MB by both nginx and PHP,
  unless the site raises **Largest upload**.
- **SQL Server**: uncomment the `encrypt` and `trust_server_certificate` lines of the `sqlsrv` connection in
  `config/database.php`, because the local server has a self-signed certificate. For a SQL Server elsewhere, install Microsoft's `msodbcsql18` package.
- Only `index.php` runs: any other `.php` address answers 404.
- FrankenPHP trusts nginx's `X-Forwarded-*` headers. If the app calls `trustProxies()` itself, include `127.0.0.1`.
- amd64 and arm64 servers only.

---

## Secrets and environment variables

From **Manage site → Environment variables / secrets**.

For .NET you can write the key as the app reads it, with `:` for sections: `Smtp:Password` is saved as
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
2. `dotnet publish -c Release` into a temporary folder (for Laravel see [What a deploy does](#what-a-deploy-does));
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
| name, domains, repository and branch, project, type and its settings (.NET channel, Laravel processes...), environment, persistent folders, health check, releases to keep | database data (see [Backups](#backups), or move it with a dump), content of persistent folders (copy `/var/www/<site>/shared`) |
| database used with its name and user, use of Redis | passwords and connection strings of the database and Redis: they are recreated |
| HTTPS and Let's Encrypt email | deploy keys: each server generates new ones |
| environment variables and secrets, if you choose to include them | internal port, releases, certificates |

Environment variables are stored in the file **in clear text**. The file is created readable only by your
user (`0600`): keep it as you would keep passwords.

**Restore**: from the main menu (**Restore / import sites from a file**) or from **Add site → Restore
from an export file**. You enter the file (you can drag it into the terminal), the tool shows the sites it
contains and, if there is more than one, you choose which ones to restore. Then:

1. if the chosen sites need a database, Redis, a .NET SDK or PHP that the server lacks, it offers to install
   it; otherwise those sites are skipped;
2. if any site uses HTTPS, it asks you to accept the Let's Encrypt terms;
3. for each site it shows the summary and flags clashes with the sites already there: same name, same
   domains, same database. While there are clashes you can only change the name, domains or database, or
   skip the site;
4. for SSH repositories it generates the new deploy key and waits for you to add it on GitHub;
5. it creates the site like the wizard does, with the environment variables of the file;
6. at the end it shows the result for each site.

Files that include Laravel, password protected or data-sharing sites cannot be read by versions of the tool before 1.5.

The database of a site restored **on the same server** is reused if it still exists (that is, if you did
not delete it when removing the site), with a new password; on another server it is created empty.

**Moving a site to another server**:

1. export the site and, if it has a database, dump its data;
2. connect to the new server and restore the site from the file;
3. import the dump into the new database;
4. point DNS to the new server and enable HTTPS from **Enable / renew HTTPS**;
5. remove the site from the old server and its old deploy key from GitHub.

---

## Backups

**Backups** in the main menu makes a daily, encrypted copy of the whole server with [restic](https://restic.net):

- a dump of every PostgreSQL and MariaDB database used by a site;
- each site's persistent files (`/var/www/<site>/shared`, without Laravel's caches and logs);
- `/etc/deploydotnet`: site descriptions, environment variables and secrets, `APP_KEY` included, and
  `/var/lib/deploydotnet` (.NET Data Protection keys).

Redis (sessions, cache, queued jobs) and SQL Server databases are **not** included: with a SQL Server site the run
is reported as failed.

**Configure.** Choose a destination **away from the server**: S3-compatible object storage, or an SFTP server or
storage box (the tool shows the public key to authorize there). A folder of the server is offered for trials only.
The tool generates the **backup password** and shows it once: keep it outside the server, in a password manager.
Without it nobody can read the backups. Then choose how many daily, weekly and monthly copies to keep, the time,
and optionally an address to call after each good backup (for example of [Healthchecks.io](https://healthchecks.io)),
which warns you when a night is missed. A failed run does not call it.

**Verify.** *Verify a backup* checks the repository, restores the dumps and loads each into a temporary database,
then drops it. The sites are not touched. Do it after configuring and every now and then: it is the proof that the
backups can be restored.

**Restore a site.** It stops the site (and the back office that shares its data), saves the current database in
`/var/lib/deploydotnet-backup/before-restore`, replaces the database with the backup's one and puts the backup's files
back. Files added afterwards stay. If the backup's `APP_KEY` differs from the current one, it is put back: **deploy**
the sites then. The server needs free space for a copy of the site's files while restoring.

**Rebuilding a lost server:**

1. provision the new server and install the database (and Redis) from **Services**;
2. recreate the sites with **Restore / import sites from a file** (export them now and then, and after changing
   variables);
3. in **Backups**, configure the same destination, answer that it already holds backups and give the password.
   Do **not** turn on the daily backup yet;
4. **Restore a site** for each site, deploy, then turn on the daily backup from **Configure**.

Without an export file, the variables are in the backup: on any computer with restic,
`restic -r <destination> restore latest --include /etc/deploydotnet --target recovered`.

The log of the nightly run is in `journalctl -u dd-backup`; the last result in **List backups**.

---

## Server layout

| What | Where |
| --- | --- |
| Site descriptions (source of truth) | `/etc/deploydotnet/sites/<site>.json` |
| Secrets (root, 0600) | `/etc/deploydotnet/env/<site>.env` |
| PHP settings of one Laravel site | `/etc/deploydotnet/php/<site>/site.ini` |
| Password of protected sites (hash; root and nginx, 0640) | `/etc/deploydotnet/access/<site>` |
| Automatic variables of Laravel sites (root, 0600) | `/etc/deploydotnet/env/<site>.defaults.env` |
| FrankenPHP configuration (classic mode) | `/etc/deploydotnet/frankenphp/<site>.Caddyfile` |
| Sources (owned by the SSH user) | `/var/www/<site>/src` |
| Releases (root:dd-<site>, read-only) | `/var/www/<site>/releases/<date>-<commit>` |
| Active release | `/var/www/<site>/current` → link to a release |
| Data the app can write (persistent folders included) | `/var/www/<site>/shared` |
| Service HOME (Data Protection keys) | `/var/lib/deploydotnet/<site>` |
| System user | `dd-<site>` (no shell) |
| Services | `/etc/systemd/system/dd-<site>.service`, `dd-<site>.<process>.service` for Laravel processes |
| nginx | `/etc/nginx/sites-available/<site>.conf` (+ link in `sites-enabled`) |
| Certificate | `/etc/letsencrypt/live/<site>/` |
| Site deploy key (owned by the SSH user, 0600) | `~/.ssh/deploydotnet/<site>_ed25519` |
| SDKs required by `global.json` and missing from apt (build only) | `/opt/deploydotnet/dotnet` |
| SQL Server and Redis admin passwords, backup settings (root, 0600) | `/etc/deploydotnet/secrets/` |
| Backup script and timer | `/usr/local/lib/deploydotnet/backup.sh`, `dd-backup.timer` |

The systemd and nginx files are generated by the tool: manual changes are overwritten by
**Regenerate configuration** and by some operations (e.g. HTTPS, domains).

Useful commands on the server:
```bash
systemctl status dd-<site>
journalctl -u dd-<site> -f
journalctl -u 'dd-<site>.*' -f      # Laravel processes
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
  `MemoryDenyWriteExecute` is deliberately left out: it would stop JIT compilers (.NET, PHP, Node.js) from working.
  FrankenPHP's service keeps `CAP_NET_BIND_SERVICE` in its bounding set, because its package marks the
  executable with it; `NoNewPrivileges` prevents it from being acquired.
- **Kestrel, FrankenPHP and Reverb on loopback only**, reachable only through nginx; a default virtual host drops unknown domains.
- **`ufw` firewall** with SSH, HTTP and HTTPS only; automatic security updates.
- **FrankenPHP's admin API is off**, so other local users cannot change its configuration.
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
| `Enabled for this site but not in composer.lock` | Add the package with `composer require` and push, or turn the feature off in **Processes** / **Settings**. |
| `composer.lock is missing` | Commit it: the server installs exactly the versions you tested. |
| `Preparing <release> failed` | `artisan migrate` or `artisan optimize` failed: the lines above say why. The site was not touched. |
| `dd-<site>.<process> is not running` after a deploy | The web part works, that process does not: see its log in **Status and logs**. |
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

- For .NET the tool does not run database migrations (see [Preparing the application](#preparing-the-application)).
- Backups cover PostgreSQL and MariaDB, not SQL Server; site exports do not include data (see [Backups](#backups)).
- One version per service at a time; changing version does not migrate data.
- One PHP version per server.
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
| `Providers/` | what depends on the stack: `ISiteProvider`, with the .NET and Laravel PHP implementations |
| `Infrastructure/` | SSH/SFTP session with sudo handling (`RemoteHost`), script loading, configuration files |
| `Services/` | provisioning, services, site management (create/deploy/rollback/remove), site registry on the server, export/import |
| `Templates/` | generation of the systemd services, the nginx virtual host and the Caddyfile |
| `Scripts/` | bash scripts run on the server (resources embedded in the executable) |
| `Ui/` | interactive menus (Spectre.Console); `ISiteUi` holds the questions that depend on the stack |

To support another stack: add a `SiteKind`, implement `ISiteProvider` and `ISiteUi`, register them in
`SiteProviders` and `SiteUis`, and write its `provision-*.sh` and `site-build-*.sh` scripts.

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
git tag v1.5.0
git push origin v1.5.0
```

The workflow:
1. builds a self-contained single executable for **Windows x64** (on a Linux runner) and for
   **macOS Apple Silicon** (on a macOS runner, because only there is the executable ad-hoc signed, as Apple Silicon requires);
2. sets the version from the tag (`v1.2.0` → `1.2.0`), shown by `deploydotnet --version`;
3. creates the zips `deploydotnet-1.2.0-win-x64.zip` and `deploydotnet-1.2.0-osx-arm64.zip`, each with the
   executable and this README, plus `SHA256SUMS.txt`;
4. publishes a GitHub Release with notes generated from the commits.

Tags with a suffix (e.g. `v1.6.0-beta.1`) become *pre-releases*. From the *Actions* tab → *Release* →
*Run workflow* you can produce the zips as artifacts without creating a release (version `0.0.0-ci.<number>`).
