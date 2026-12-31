# Changelog

All notable changes to DeployDotNet are listed here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- **Backups** in the main menu: daily encrypted backups (restic) of the databases, the sites' persistent files and
  their configuration, to S3-compatible storage or SFTP, with retention, a verification that loads the dumps into
  temporary databases, and the restore of a site.
- Site settings for what an app needs from the server: **Ubuntu packages** and **PostgreSQL extensions** (e.g.
  `postgis`), installed at every deploy if missing, and **Largest upload**, which raises the limit of nginx and, for
  Laravel, of PHP for that site only.
- *Upload a local folder* from the site menu: copies a folder of your computer, subfolders included, into the site's
  persistent files (e.g. images for a seeder).

## [1.5.0] - 2026-12-24

### Added

- **Laravel PHP (v13) sites**, served by FrankenPHP as a systemd service, in classic mode or with Octane: Composer
  and asset build, migrations and `artisan optimize` before the switch, shared `storage`, health check on
  `/up`, automatic rollback.
- **Processes** of Laravel sites, each one a systemd service: queue workers, scheduler, Horizon, Reverb
  (WebSockets, through nginx), Inertia SSR, Pulse, Nightwatch and any other artisan command.
- **Several apps from one repository**: a site can use the database, the files and the encryption key of another one
  (e.g. a back office next to the public site).
- Creating a site refuses a database, or a database user, that another site already uses: it would have changed its password.
- **Password protection** for any site, .NET or Laravel: username and password asked by nginx, with paths left open
  for webhooks. From the site menu or when adding a site.
- *Seed the database* from the menu of a Laravel site: all the seeders, one, or from scratch. An option installs the
  Composer dev packages too (Faker).
- *Run an artisan command* from the site menu.
- *Provision server* asks what the server will host and installs .NET, or PHP 8.5 / 8.4 / 8.3 with
  FrankenPHP, Composer and Node.js. Adding a site offers to install a missing runtime.
- Redis can be installed for "cache and queues", so it never evicts queued jobs.
- Laravel apps in a monorepo, with local Composer packages (`path` repositories).
- *Remove site* also deletes the keys of a Laravel site from Redis.
- *Status and logs* can show a single process of the site.

### Changed

- Everything that depends on the stack is behind common interfaces (`ISiteProvider`, `ISiteUi`), implemented
  for .NET and Laravel PHP. .NET sites and their exports work as before.
- Exports that include Laravel, password protected or data-sharing sites use format version 2, which earlier versions refuse.
- When an installation fails, package repositories that existed before are put back instead of removed.

### Fixed

- Leftover Italian messages in the SQL Server installation.

## [1.4.1] - 2026-12-17

### Added

- When a deploy fails because the app writes inside its read-only release folder ("Read-only file system"),
  the tool names the folder to make persistent; from the site menu it offers to add it and deploy again.

### Fixed

- A leftover Italian message when a failed release is discarded.

## [1.4.0] - 2026-12-17

### Added

- **Persistent folders** per site (e.g. `App_Data`, `wwwroot/uploads`), set when adding the site or in
  *Settings*: at every deploy they become links to `/var/www/<site>/shared`, so the app can write there and
  the data survives deploys. The first time, the published content of the folder is copied there. They are
  included in site exports.

## [1.3.1] - 2026-12-17

### Added

- When a repository's `global.json` asks for a .NET SDK the server lacks (apt only ships the 1xx
  feature band), the build installs it with Microsoft's `dotnet-install.sh` in `/opt/deploydotnet/dotnet`
  and uses it for builds only. *Server status* lists these SDKs.

### Fixed

- Deploy key check: when the key works but the branch does not exist, the tool no longer says "No access
  yet". It lists the repository's branches and, while creating a site, lets you pick one.
- Leftover Italian messages in the deploy key check and in site removal.

## [1.3.0] - 2026-12-17

### Added

- **Site export** to a JSON file, from the site menu or from the main menu (choosing which sites to
  include). The file holds the configuration and, if you choose so, environment variables and secrets; it
  holds no database data, deploy keys or generated connection strings. Only your user can read it.
- **Site restore from a file**, from the main menu or from *Add site*, on the same server or on another
  one:
  - choice of the sites to restore;
  - installation of missing databases, Redis and .NET SDKs;
  - check for name, domain and database clashes with the existing sites;
  - a new deploy key for each site;
  - the database is reused if it still exists on the server.
- **Editable site domains** from the site menu: add, change and remove, with a check for clashes with the
  other sites. If the site has an HTTPS certificate, the tool checks the new domains' DNS and renews the
  certificate.

### Changed

- **Everything is in English**: menus, messages, server-side script output, README and changelog.

## [1.2.0] - 2026-12-17

### Added

- **Per-site deploy keys**: for SSH repositories the tool generates on the server an ed25519 key
  dedicated to each site (GitHub accepts each public key on one repository only).
  - While creating the site it shows the key, with a link to the repository's *Deploy keys* page, and
    checks access before cloning.
  - The new **GitHub deploy key** item of the site menu shows key and fingerprint, verifies access and
    regenerates the key, activating it only after the check.
  - Existing sites, which use the server's general key, can be migrated.
  - The key is deleted together with the site.
- Repository URLs in the `ssh://` form.

## [1.1.0] - 2026-12-14

### Added

- **Services menu** to install and uninstall PostgreSQL, MariaDB, SQL Server and Redis on the server.
  It shows state, version, package source and the sites using each service.
- **Version choice** for every service, with the versions compatible with Ubuntu 26.04:
  - PostgreSQL 18 (Ubuntu archive), 19, 17, 16, 15 (PGDG repository);
  - MariaDB 11.8 LTS (Ubuntu archive), 12.3 LTS, 13.1 rolling (`deb.mariadb.org` mirrors);
  - SQL Server 2025 in the Express, Developer, Standard and Enterprise editions. On Ubuntu 26.04 it uses
    Microsoft's `mssql-server-preview` channel and stays on 17.x thanks to an apt pin;
  - Redis 8.0 (Ubuntu archive) or the latest 8.x from `packages.redis.io`.
- **SQL Server as a site database**: dedicated login and database, with the `db_owner` role.
- **Redis for sites**: the wizard can connect it and adds `ConnectionStrings:Redis`.
- The **Add site** wizard offers the installed databases and can install one on the spot.
- **Uninstalling** a service either keeping its data (reinstalling the same version finds it again) or
  deleting it. Not possible while a site uses the service.
- `CHANGELOG.md`.

### Changed

- **Provisioning** no longer installs databases: at the end it offers to open the Services menu.
- **Server status** also shows SQL Server and Redis.
- **Generated passwords** always contain upper case, lower case and digits, as SQL Server requires.
- **Creating a database** no longer installs the engine automatically: if it is missing, the tool says to
  install it from Services.
- The project **version** is 1.1.0; releases still take it from the tag.

### Fixed

- **Remote scripts** run with their input closed, so an unexpected question (for example dpkg about a
  modified configuration file) makes them fail at once instead of hanging.
- **apt installs** keep existing configuration files without asking.
- **SSH connection**: keep-alive every 30 seconds, so long phases without output don't leave the
  connection hanging.
- **Installation failing half-way**: the repositories just added are removed, so apt stays usable.
- **MariaDB and Redis listen on localhost only**; after installation the tool checks it for MariaDB.

## [1.0.0] - 2026-12-11

First public version.

### Added

- Interactive menu to manage several servers over SSH, with the host key pinned on the first connection
  and sudo with or without a password.
- Ubuntu **provisioning**: nginx, .NET SDK 10 and 11 (Ubuntu archive or `dotnet/backports` PPA), ufw,
  certbot, automatic security updates, a default virtual host that drops unknown domains.
- **ASP.NET Core / Blazor sites**: clone from GitHub, `dotnet publish` on the server, a system user and a
  systemd service per site (with sandboxing), nginx reverse proxy with WebSocket support, optional
  PostgreSQL or MariaDB database.
- **Release-based deploys** with health check, automatic and manual rollback, configurable number of kept
  releases.
- **HTTPS** with Let's Encrypt, with a DNS check before requesting the certificate.
- **Environment variables and secrets management**, with keys in `Section:Key` form converted to
  `Section__Key`.
- Editable **site settings**: `.csproj` project, .NET channel, environment, health check, branch.
- **Automatic GitHub releases** for Windows x64 and macOS Apple Silicon.

[1.4.1]: https://github.com/centamiv/DeployDotNet/compare/v1.4.0...v1.4.1
[1.4.0]: https://github.com/centamiv/DeployDotNet/compare/v1.3.1...v1.4.0
[1.3.1]: https://github.com/centamiv/DeployDotNet/compare/v1.3.0...v1.3.1
[1.3.0]: https://github.com/centamiv/DeployDotNet/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/centamiv/DeployDotNet/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/centamiv/DeployDotNet/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/centamiv/DeployDotNet/releases/tag/v1.0.0
