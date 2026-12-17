# Changelog

Tutte le modifiche rilevanti di DeployDotNet sono elencate qui.
Il formato segue [Keep a Changelog](https://keepachangelog.com/it-IT/1.1.0/) e il progetto usa il
[Semantic Versioning](https://semver.org/lang/it/).

## [Non rilasciato]

### Aggiunto

- **Deploy key per sito**: per i repository SSH il tool genera sul server una chiave ed25519 dedicata a
  ogni sito (GitHub accetta ogni chiave pubblica su un solo repository).
  - Nella creazione del sito la mostra, con il link alla pagina *Deploy keys* del repository, e
    verifica l'accesso prima di clonare.
  - Nel menu del sito la nuova voce **Deploy key GitHub** mostra chiave e impronta, verifica l'accesso
    e rigenera la chiave, attivandola solo dopo la verifica.
  - Migra i siti esistenti, che usano la chiave generale del server.
  - La chiave viene eliminata con il sito.
- URL dei repository nel formato `ssh://`.

## [1.1.0] - 2026-12-14

### Aggiunto

- **Menu Servizi** per installare e disinstallare dal server PostgreSQL, MariaDB, SQL Server e Redis.
  Mostra stato, versione, origine dei pacchetti e siti che usano ciascun servizio.
- **Scelta della versione** di ogni servizio, con le versioni compatibili con Ubuntu 26.04:
  - PostgreSQL 18 (archivio Ubuntu), 19, 17, 16, 15 (repository PGDG);
  - MariaDB 11.8 LTS (archivio Ubuntu), 12.3 LTS, 13.1 rolling (mirror `deb.mariadb.org`);
  - SQL Server 2025 nelle edizioni Express, Developer, Standard ed Enterprise. Su Ubuntu 26.04 usa il
    canale `mssql-server-preview` di Microsoft e resta fisso sulla 17.x grazie a un pin apt;
  - Redis 8.0 (archivio Ubuntu) o l'ultima 8.x da `packages.redis.io`.
- **SQL Server come database dei siti**: login e database dedicati, con il ruolo `db_owner`.
- **Redis per i siti**: il wizard può collegarlo e aggiunge `ConnectionStrings:Redis`.
- Il wizard **Aggiungi sito** propone i database installati e permette di installarne uno al momento.
- **Disinstallazione** di un servizio a scelta conservando i dati (una reinstallazione della stessa
  versione li ritrova) oppure eliminandoli. Non è possibile se un sito usa il servizio.
- `CHANGELOG.md`.

### Modificato

- Il **Provisioning** non installa più i database: alla fine propone di aprire il menu Servizi.
- **Stato server** mostra anche SQL Server e Redis.
- Le **password generate** contengono sempre maiuscole, minuscole e cifre, come richiede SQL Server.
- La **creazione di un database** non installa più il motore in automatico: se manca, il tool indica di
  installarlo da Servizi.
- La **versione** nel progetto è 1.1.0; le release continuano a prenderla dal tag.

### Corretto

- **Script remoti**: girano con l'input chiuso, quindi una domanda imprevista (per esempio dpkg su un file
  di configurazione modificato) li fa fallire subito invece di bloccarli.
- **Installazioni apt**: mantengono i file di configurazione esistenti senza chiedere.
- **Connessione SSH**: keep-alive ogni 30 secondi, così le fasi lunghe senza output non lasciano la
  connessione appesa.
- **Installazione fallita a metà**: i repository appena aggiunti vengono rimossi, così apt resta utilizzabile.
- **MariaDB e Redis ascoltano solo su localhost**; dopo l'installazione il tool lo verifica per MariaDB.

## [1.0.0] - 2026-12-11

Prima versione pubblica.

### Aggiunto

- Menu interattivo per gestire più server via SSH, con la host key fissata al primo collegamento e
  sudo con o senza password.
- **Provisioning** di Ubuntu: nginx, .NET SDK 10 e 11 (archivio Ubuntu o PPA `dotnet/backports`), ufw,
  certbot, aggiornamenti di sicurezza automatici, virtual host di default che scarta i domini sconosciuti.
- **Siti ASP.NET Core / Blazor**: clone da GitHub, `dotnet publish` sul server, utente di sistema e
  servizio systemd per sito (con sandboxing), reverse proxy nginx con supporto WebSocket, database
  PostgreSQL o MariaDB opzionale.
- **Deploy a release** con health check, rollback automatico e manuale, numero di release conservate
  configurabile.
- **HTTPS** con Let's Encrypt, con controllo dei DNS prima della richiesta del certificato.
- **Gestione di variabili d'ambiente e segreti**, con le chiavi in formato `Sezione:Chiave` convertite in
  `Sezione__Chiave`.
- **Impostazioni del sito** modificabili: progetto `.csproj`, canale .NET, ambiente, health check, branch.
- **Release automatiche su GitHub** per Windows x64 e macOS Apple Silicon.

[Non rilasciato]: https://github.com/centamiv/DeployDotNet/compare/v1.1.0...HEAD
[1.1.0]: https://github.com/centamiv/DeployDotNet/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/centamiv/DeployDotNet/releases/tag/v1.0.0
