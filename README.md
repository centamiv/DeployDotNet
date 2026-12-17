# DeployDotNet

**DeployDotNet** è un tool da riga di comando, con menu interattivo, per mettere online applicazioni
**ASP.NET Core e Blazor** (.NET 10 e .NET 11) su un **VPS Ubuntu**. Fa tre cose:

1. **Provisioning del server**: installa e configura tutto quello che serve (nginx, SDK .NET, firewall,
   certbot, aggiornamenti di sicurezza automatici).
2. **Servizi**: installa e disinstalla PostgreSQL, MariaDB, SQL Server e Redis, scegliendo la versione.
3. **Gestione dei siti**: aggiunge, aggiorna e rimuove applicazioni, ciascuna con il proprio utente di
   sistema, servizio systemd, virtual host nginx, certificato HTTPS, database e segreti.

Lavora interamente da remoto: lo lanci sul tuo computer (Windows o Mac), lui si collega al VPS via SSH e
fa il lavoro. Il VPS scarica i sorgenti da GitHub e compila l'applicazione in locale, quindi sul tuo
computer non serve né il codice dell'app né il .NET SDK.

La configurazione segue la guida Microsoft
[*Host ASP.NET Core on Linux with Nginx*](https://learn.microsoft.com/aspnet/core/host-and-deploy/linux-nginx),
con in più un deploy a release con health check e rollback automatico.

---

## Indice

- [Come funziona](#come-funziona)
- [Requisiti](#requisiti)
- [Installazione](#installazione)
- [Primo utilizzo, passo per passo](#primo-utilizzo-passo-per-passo)
- [I menu](#i-menu)
- [Database e Redis](#database-e-redis)
- [Preparare l'applicazione](#preparare-lapplicazione)
- [Segreti e variabili d'ambiente](#segreti-e-variabili-dambiente)
- [HTTPS e DNS](#https-e-dns)
- [Deploy e rollback](#deploy-e-rollback)
- [Com'è organizzato il server](#comè-organizzato-il-server)
- [Sicurezza](#sicurezza)
- [Risoluzione dei problemi](#risoluzione-dei-problemi)
- [Limiti attuali](#limiti-attuali)
- [Sviluppo](#sviluppo)
- [Pubblicare una nuova versione](#pubblicare-una-nuova-versione)

---

## Come funziona

```
 Il tuo computer                          VPS Ubuntu
┌──────────────────┐   SSH (chiave)   ┌──────────────────────────────────────────────┐
│  deploydotnet    │ ───────────────▶ │  utente "ubuntu" (sudo)                      │
│  (menu)          │                  │    │ git clone / pull ◀──── GitHub           │
│                  │                  │    │ dotnet publish                          │
│  ~/.config/      │                  │    ▼                                         │
│   deploydotnet/  │                  │  /var/www/<sito>/releases/<data>-<commit>    │
│   config.json    │                  │                                              │
└──────────────────┘                  │  Internet ─▶ nginx :80/:443 ─▶ Kestrel       │
                                      │              (TLS, WebSocket)  127.0.0.1:5000│
                                      │                                systemd       │
                                      │                                utente dd-<sito>
                                      └──────────────────────────────────────────────┘
```

- **Sul tuo computer** il tool salva solo i profili dei server (host, utente, chiave, impronta della host key).
- **Sul VPS** sta tutto il resto, compresa la descrizione di ogni sito (`/etc/deploydotnet/sites/*.json`).
  Il server è la fonte di verità: puoi gestire gli stessi siti da più computer.
- Ogni operazione privilegiata è uno script bash che il tool carica via SFTP in un file temporaneo
  privato, esegue con `sudo` e cancella. Gli script sono in [`src/DeployDotNet/Scripts`](src/DeployDotNet/Scripts):
  puoi leggerli per sapere esattamente cosa viene fatto sul server.
- Kestrel, il server web di ASP.NET Core, ascolta solo su `127.0.0.1`. Dall'esterno si raggiunge solo nginx,
  che fa da reverse proxy, gestisce HTTPS e inoltra anche le connessioni WebSocket di Blazor Server e SignalR.

---

## Requisiti

**Sul tuo computer**
- Windows 10/11 x64 oppure macOS su Apple Silicon (M1 e successivi).
- Una chiave SSH privata (es. `~/.ssh/id_ed25519`) autorizzata sul VPS.
- Nient'altro: l'eseguibile di release è self-contained e non richiede .NET installato.

**Sul VPS**
- Ubuntu 22.04 o successivo (testato su Ubuntu 26.04 LTS).
- Un utente raggiungibile in SSH con la tua chiave e con privilegi `sudo` (con o senza password).
  Sulle immagini cloud di Ubuntu è di solito `ubuntu`, con sudo senza password.
- Per i repository privati, la possibilità di aggiungere una *deploy key* al repository GitHub (vedi sotto).
- Porte 22, 80 e 443 raggiungibili. Se il provider ha un firewall esterno, va aperto anche lì.

**Accesso del VPS a GitHub**

Il VPS clona e aggiorna il repository da solo:

- **Repository pubblico**: usa l'URL HTTPS (`https://github.com/org/repo.git`), non serve altro.
- **Repository privato**: usa l'URL SSH (`git@github.com:org/repo.git` oppure
  `ssh://git@github.com/org/repo.git`). Il tool genera sul server una **deploy key dedicata a ogni sito**
  e te la mostra durante la creazione: la aggiungi al repository su GitHub e il tool verifica l'accesso
  prima di proseguire (dettagli in [Deploy key](#deploy-key)). GitHub accetta ogni chiave pubblica su un
  solo repository, per questo ogni sito ha la sua.

---

## Installazione

### Da release (consigliato)

Scarica lo zip per il tuo sistema dalla pagina *Releases* del repository:

| Sistema | File |
| --- | --- |
| Windows x64 | `deploydotnet-<versione>-win-x64.zip` |
| macOS Apple Silicon | `deploydotnet-<versione>-osx-arm64.zip` |

Ogni release include `SHA256SUMS.txt` per verificare l'integrità dei file.

**Windows**: estrai lo zip e lancia `deploydotnet.exe` da Windows Terminal o PowerShell.
Al primo avvio SmartScreen può avvisare che l'app non è riconosciuta: *Ulteriori informazioni* → *Esegui comunque*.

**macOS**: estrai lo zip e lancia dal Terminale:
```bash
cd ~/Downloads/deploydotnet-*-osx-arm64
xattr -dr com.apple.quarantine deploydotnet   # l'eseguibile non è notarizzato da Apple
./deploydotnet
```
Per averlo sempre disponibile puoi spostarlo in `/usr/local/bin`.

### Dai sorgenti

Serve il .NET 10 SDK.
```bash
git clone <questo-repository>
cd DeployDotNet
dotnet run --project src/DeployDotNet
```

### Opzioni da riga di comando

```text
deploydotnet             avvia il menu interattivo
deploydotnet --version   mostra la versione
deploydotnet --help      mostra l'aiuto e il percorso della configurazione
```

---

## Primo utilizzo, passo per passo

### 1. Aggiungi il server

Avvia il tool e scegli **+ Aggiungi server**:

| Campo | Esempio | Note |
| --- | --- | --- |
| Nome | `produzione` | etichetta locale, a tua scelta |
| Host o IP | `203.0.113.10` | |
| Porta SSH | `22` | |
| Utente | `ubuntu` | deve avere `sudo` |
| Chiave privata | `~/.ssh/id_ed25519` | su Windows `~` è la cartella utente |

Le chiavi protette da passphrase sono supportate: la passphrase viene chiesta alla connessione.
L'agente SSH non viene usato.

### 2. Connettiti e verifica la host key

Selezionando il server, al primo collegamento il tool mostra l'impronta SHA256 della host key e chiede
se è attendibile. Puoi verificarla dalla console web del provider con:
```bash
ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub
```
Una volta accettata, l'impronta viene salvata nel profilo. Se in futuro cambia, la connessione viene
rifiutata (protezione da man-in-the-middle). Se sudo richiede la password, il tool la chiede una volta:
la tiene solo in memoria e non la salva.

### 3. Provisioning del server

Dal menu principale scegli **Provisioning server** e seleziona gli SDK .NET da installare (10.0, 11.0
o entrambi). Alla fine il tool chiede se vuoi installare subito un database o Redis: puoi farlo anche
dopo, dal menu **Servizi** o direttamente durante la creazione di un sito
(vedi [Database e Redis](#database-e-redis)).

Il provisioning si può ripetere quando vuoi senza danni: lo stesso comando aggiorna e ripara.
Dettagli in [`provision-server.sh`](src/DeployDotNet/Scripts/provision-server.sh):

- pacchetti di base, nginx, git, certbot, `unattended-upgrades` per le patch di sicurezza (comprese quelle di .NET);
- .NET SDK da apt: prima l'archivio Ubuntu, poi il PPA ufficiale `dotnet/backports` se il canale non c'è;
- firewall `ufw`: solo SSH, HTTP e HTTPS;
- nginx: rimozione del sito di default, mappa per l'upgrade WebSocket, virtual host "catch-all"
  che scarta le richieste per domini non configurati;
- registrazione della host key di GitHub per l'utente SSH.

### 4. Aggiungi un sito

Scegli **Aggiungi sito** e rispondi alle domande:

| Domanda | Esempio | Note |
| --- | --- | --- |
| Nome sito | `shop` | 3-30 caratteri, minuscole, cifre e `-`. Diventa utente `dd-shop`, servizio `dd-shop.service`, cartella `/var/www/shop` |
| Domini | `shop.example.com www.shop.example.com` | separati da spazio o virgola |
| Repository | `git@github.com:org/shop.git` | SSH (`git@…`, `ssh://…`) o HTTPS |
| Branch | `main` | |
| Percorso del .csproj | `src/Shop.Web/Shop.Web.csproj` | relativo alla radice del repo, il progetto web da pubblicare |
| .NET SDK | `10.0` | deve essere installato dal provisioning |
| `ASPNETCORE_ENVIRONMENT` | `Production` | |
| Database | `PostgreSQL 18.7` / `Nessuno` | elenca i database installati sul server; quelli non installati si possono installare al momento, scegliendo la versione |
| Redis | sì / no | aggiunge la connection string `ConnectionStrings:Redis`; se Redis non è installato lo installa |
| HTTPS | sì | richiede email e l'accettazione dei termini di Let's Encrypt |

Dopo il riepilogo e la conferma, se il repository è SSH il tool genera la deploy key del sito, la
mostra con il link alla pagina *Deploy keys* del repository e aspetta che tu la aggiunga: con
**verifica l'accesso** controlla che il server legga il repository e che il branch esista. Se annulli, la
chiave viene eliminata e il sito non viene creato. Poi il tool:
1. crea database e utente con una password casuale e salva la connection string tra i segreti
   (e, se richiesto, quella di Redis);
2. crea l'utente di sistema e le cartelle e clona il repository;
3. compila (`dotnet publish -c Release`) e crea la prima release;
4. scrive il servizio systemd, avvia l'app e controlla che risponda;
5. scrive il virtual host nginx;
6. se richiesto, controlla i DNS e ottiene il certificato HTTPS.

Se qualcosa va storto (es. percorso del `.csproj` sbagliato), il sito resta registrato: correggi da
**Aggiorna sito → Impostazioni** e rilancia il **Deploy**, che completa anche i passaggi rimasti indietro
(nginx, HTTPS).

---

## I menu

### Menu principale

| Voce | Cosa fa |
| --- | --- |
| Elenco siti | tabella con domini, branch, .NET, porta, database, stato HTTPS, release attiva, ultimo deploy |
| Aggiungi sito | procedura guidata descritta sopra |
| Aggiorna sito | sottomenu di gestione del sito (sotto) |
| Rimuovi sito | elimina servizio, nginx, file, utente; chiede se eliminare anche database e certificato; per sicurezza richiede di digitare il nome del sito |
| Servizi | installa e disinstalla PostgreSQL, MariaDB, SQL Server e Redis (vedi sotto) |
| Provisioning server | installa / aggiorna il software di base |
| Stato server | sistema operativo, uptime, disco, RAM, versioni di nginx e .NET, stato di database e Redis |
| Cambia server / Disconnetti | torna alla scelta del server |

### Aggiorna sito

| Voce | Cosa fa |
| --- | --- |
| Deploy ultima versione | `git pull` del branch, `dotnet publish`, nuova release, riavvio, health check, rollback automatico se fallisce |
| Rollback a una release precedente | riattiva una delle release conservate |
| Riavvia servizio | `systemctl restart` |
| Stato e log | `systemctl status` e le ultime righe di `journalctl` |
| Variabili d'ambiente / segreti | aggiunge, modifica, rimuove variabili; salva e riavvia |
| Impostazioni | progetto `.csproj` (scelto dall'elenco di quelli nel repo), canale .NET, `ASPNETCORE_ENVIRONMENT`, percorso dell'health check, numero di release da conservare |
| Cambia branch | cambia il branch da cui fare deploy |
| Deploy key GitHub | mostra la chiave pubblica del sito, verifica l'accesso al repository, la rigenera (vedi [Deploy key](#deploy-key)) |
| Abilita / rinnova HTTPS | controlla i DNS e chiede il certificato a Let's Encrypt |
| Rigenera configurazione | riscrive servizio systemd e nginx dai modelli attuali e riavvia (utile dopo un aggiornamento del tool) |

### Deploy key

Ogni sito con un repository SSH ha una propria chiave ed25519, generata sul server:

- si trova in `~/.ssh/deploydotnet/<sito>_ed25519` dell'utente SSH, che è quello che esegue `git`;
- il clone del sito la usa tramite `core.sshCommand` (con `IdentitiesOnly`), quindi per quel repository
  non viene provata nessun'altra chiave del server;
- su GitHub va aggiunta in *Settings → Deploy keys* del repository, **senza** "Allow write access";
- viene eliminata quando rimuovi il sito (ricordati di toglierla anche da GitHub).

Da **Aggiorna sito → Deploy key GitHub** puoi:

- **vedere la chiave** pubblica e la sua impronta, per ritrovarla su GitHub;
- **verificare l'accesso** al repository;
- **rigenerarla**: il tool crea una nuova chiave, te la mostra e la attiva solo dopo aver verificato che
  funziona. Fino a quel momento il sito continua a usare quella vecchia, che poi puoi rimuovere da GitHub.
  Se interrompi a metà, i deploy continuano a funzionare.

I siti creati con versioni precedenti usano la chiave SSH generale dell'utente del server. La stessa voce
di menu propone di generare una chiave dedicata, che sostituisce quella generale solo dopo la verifica.

---

## Database e Redis

Il menu **Servizi** mostra una tabella con ogni servizio: stato, versione installata, origine dei
pacchetti e siti che lo usano. Da lì puoi installarne o disinstallarne uno.

### Versioni disponibili (Ubuntu 26.04)

Quando una versione è nell'archivio di Ubuntu viene presa da lì, perché riceve le patch di sicurezza
in automatico tramite `unattended-upgrades`. Le altre arrivano dal repository ufficiale del produttore,
aggiunto al momento e rimosso con la disinstallazione.

| Servizio | Versioni | Origine |
| --- | --- | --- |
| PostgreSQL | **18** (consigliata), 19, 17, 16, 15 | 18: archivio Ubuntu; le altre: [PGDG](https://wiki.postgresql.org/wiki/Apt) |
| MariaDB | **11.8 LTS** (consigliata), 12.3 LTS, 13.1 rolling | 11.8: archivio Ubuntu; le altre: mirror ufficiali `deb.mariadb.org` |
| SQL Server | 2025 (17.x), edizioni Express, Developer, Standard, Enterprise | repository Microsoft; su 26.04 il canale `mssql-server-preview` |
| Redis | **8.0** (consigliata), 8.x più recente | 8.0: archivio Ubuntu; l'altra: `packages.redis.io` |

Le versioni dai repository esterni **non** si aggiornano da sole: per le patch usa `sudo apt upgrade`
sul server. Rispetto alla versione scelta ricevono solo aggiornamenti minori (PostgreSQL 17 resta 17,
MariaDB 12.3 resta 12.3); Redis da `packages.redis.io` segue invece l'ultima versione pubblicata.

### Cosa configura il tool

- **Tutti i servizi ascoltano solo su localhost** (oltre al firewall, che comunque blocca le loro porte).
- **PostgreSQL / MariaDB**: autenticazione amministrativa locale come root (`sudo -u postgres psql`,
  `sudo mariadb`). Ogni sito riceve un database e un utente propri con password casuale.
- **SQL Server**:
  - la password di `sa` è generata e salvata in `/etc/deploydotnet/secrets/sqlserver.env` (solo root);
  - per ogni sito il tool crea un login con il ruolo `db_owner` sul suo database;
  - durante l'installazione chiede l'edizione, la memoria massima (default: metà della RAM, minimo
    2 GB) e l'accettazione della licenza Microsoft;
  - installa anche `sqlcmd` (`/opt/mssql-tools18/bin/sqlcmd`).
  > **Attenzione**: per Ubuntu 26.04 Microsoft pubblica SQL Server 2025 solo nel canale di anteprima
  > (`packages.microsoft.com/ubuntu/26.04/mssql-server-preview`): stessa versione 17.x, ma il supporto a
  > 26.04 non è ancora certificato per la produzione. Il tool sceglie da solo il canale migliore
  > disponibile: quello 2025 per la versione di Ubuntu del server, se esiste (Microsoft lo pubblicherà
  > alla certificazione); altrimenti il preview; altrimenti i pacchetti per 24.04. Installa sempre una
  > build 17.x e la blocca con un pin apt, così il canale preview non porta a una versione successiva in
  > anteprima. Per dati importanti, finché il supporto è in anteprima, valuta PostgreSQL o un server
  > Ubuntu 24.04.
  > Express è gratuita anche in produzione (fino a 50 GB per database); **Developer non è utilizzabile in
  > produzione**; Standard ed Enterprise richiedono una licenza.
- **Redis**:
  - password generata (`requirepass`), salvata in `/etc/deploydotnet/secrets/redis.env`;
  - memoria massima a scelta (default 256 MB): oltre il limite elimina le chiavi usate meno di recente
    (`allkeys-lru`), adatto alla cache. Con `0` non c'è limite;
  - le impostazioni del tool sono in `/etc/redis/deploydotnet.conf`, incluso in fondo a `redis.conf`.

### Disinstallare e cambiare versione

- Un servizio usato da un sito non si può disinstallare: rimuovi prima il sito (con il suo database).
- Alla disinstallazione il tool chiede se eliminare anche **dati e configurazione**:
  - **sì**: elimina tutto (database, file di configurazione, password salvate). È irreversibile;
  - **no**: elimina solo i programmi. Reinstallando la stessa versione ritrovi i dati e le password.
- Per cambiare versione: disinstalla e reinstalla. Il tool **non migra i dati** tra versioni principali
  diverse (es. PostgreSQL 17 → 18). Se ti servono, fai prima un dump (`pg_dump`, `mariadb-dump`) e
  ripristinalo dopo.
- Se un'installazione fallisce, i repository appena aggiunti vengono rimossi, così `apt` resta in ordine.

---

## Preparare l'applicazione

Nella maggior parte dei casi un'app ASP.NET Core o Blazor funziona senza modifiche. Il tool imposta
queste variabili sul servizio:

| Variabile | Valore | Effetto |
| --- | --- | --- |
| `ASPNETCORE_URLS` | `http://127.0.0.1:<porta>` | porta interna assegnata dal tool (da 5000 in su) |
| `ASPNETCORE_ENVIRONMENT` | `Production` (configurabile) | carica `appsettings.Production.json` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` | l'app vede IP client e schema (`https`) reali, senza codice aggiuntivo |
| `ASPNETCORE_HTTPS_PORT` | `443` | solo con HTTPS attivo, per `UseHttpsRedirection` |
| `DEPLOY_SHARED_PATH` | `/var/www/<sito>/shared` | cartella scrivibile e persistente tra i deploy |

Cose a cui fare attenzione:

- **Non fissare le porte di Kestrel** in `appsettings.json` (sezione `Kestrel:Endpoints`) o con `UseUrls`
  nel codice: sovrascriverebbero `ASPNETCORE_URLS` e nginx non troverebbe l'app.
- **File scrivibili**: i file dell'app sono in sola lettura per il servizio (protezione in caso di
  compromissione). Upload, database SQLite, cache vanno in `DEPLOY_SHARED_PATH`:
  ```csharp
  var dataDir = Environment.GetEnvironmentVariable("DEPLOY_SHARED_PATH") ?? builder.Environment.ContentRootPath;
  ```
- **Chiavi Data Protection** (cookie di autenticazione, antiforgery): vengono salvate automaticamente
  nella HOME del servizio (`/var/lib/deploydotnet/<sito>`) e sopravvivono a deploy e riavvii. Non serve configurarle.
- **Database**: la connection string arriva come `ConnectionStrings:DefaultConnection`:
  ```csharp
  builder.Services.AddDbContext<AppDb>(o =>
      o.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));   // PostgreSQL
  // MariaDB (Pomelo): o.UseMySql(cs, ServerVersion.AutoDetect(cs))
  // SQL Server:      o.UseSqlServer(cs)   (Server=127.0.0.1,1433;...;TrustServerCertificate=True)
  ```
- **Redis**: se l'hai collegato, la connection string arriva come `ConnectionStrings:Redis`
  (`localhost:6379,password=...`):
  ```csharp
  builder.Services.AddStackExchangeRedisCache(o =>
      o.Configuration = builder.Configuration.GetConnectionString("Redis"));
  ```
  Redis è condiviso tra i siti del server: se più siti lo usano, dai a ciascuno un prefisso
  (`o.InstanceName = "shop:"`).
- **Migrazioni EF Core**: il tool non le esegue. Il modo più semplice è applicarle all'avvio:
  ```csharp
  using (var scope = app.Services.CreateScope())
      scope.ServiceProvider.GetRequiredService<AppDb>().Database.Migrate();
  ```
- **Health check**: dopo ogni deploy il tool fa una richiesta a `http://127.0.0.1:<porta>/` (configurabile)
  e considera l'app sana se risponde entro 30 secondi con un codice HTTP sotto 500. Se usi
  `app.MapHealthChecks("/health")`, imposta `/health` nelle Impostazioni del sito.
- **Log**: tutto quello che l'app scrive su console finisce in journald (**Stato e log** nel menu, oppure
  `journalctl -u dd-<sito> -f` sul server).
- **Blazor Server / Interactive Server**: WebSocket e connessioni lunghe sono già gestite da nginx.
- **Più progetti nel repository**: indica il progetto web. I progetti referenziati (es. `*.Client` di
  Blazor WebAssembly/Auto) vengono pubblicati insieme a lui.
- **SDK**: se il repository non ha un `global.json`, il tool ne crea uno temporaneo che fissa l'ultimo
  SDK installato del canale scelto. Se il repository ne ha uno, viene rispettato.

---

## Segreti e variabili d'ambiente

Da **Aggiorna sito → Variabili d'ambiente / segreti**.

Puoi scrivere la chiave come la legge l'app, con i `:` delle sezioni: `Smtp:Password` viene salvata come
`Smtp__Password`. Le variabili d'ambiente su Linux non ammettono `:`, e ASP.NET Core riconverte `__` in `:`.
Nell'app la leggi normalmente:

```csharp
builder.Configuration["Smtp:Password"];
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
```

- I valori si digitano senza che compaiano a schermo; nella tabella si vedono solo i primi due caratteri.
- Le variabili d'ambiente hanno la precedenza su `appsettings*.json`: lascia nel repository le impostazioni
  non segrete e metti sul server solo i segreti.
- **Salva e riavvia** scrive il file e riavvia il servizio, che legge i nuovi valori.
- I segreti stanno in `/etc/deploydotnet/env/<sito>.env`, leggibile solo da root, e systemd li passa al
  processo all'avvio. Non finiscono nel repository né tra i file della release.
- La chiave deve corrispondere esattamente a quella che legge l'app: un errore di battitura
  (`Smpt` invece di `Smtp`) viene ignorato in silenzio. La colonna "Chiave nell'app" aiuta a controllare.

---

## HTTPS e DNS

Il certificato è emesso da Let's Encrypt con certbot e si rinnova da solo (timer di certbot, con reload
di nginx a ogni rinnovo). Il TLS è configurato dal tool nel virtual host (TLS 1.2/1.3, HTTP/2,
redirect da HTTP a HTTPS).

Prima di chiamare certbot il tool controlla che **ogni dominio abbia un record A o AAAA che punta a questo
server**. Let's Encrypt concede solo 5 validazioni fallite all'ora per dominio, quindi conviene non sprecarle.
Se il controllo fallisce, il messaggio indica cosa manca e gli IP da usare.

Record da creare presso il tuo DNS (es. OVH, Cloudflare...):

| Nome | Tipo | Valore |
| --- | --- | --- |
| `@` (dominio principale) | A | IPv4 del VPS |
| `@` | AAAA | IPv6 del VPS (facoltativo) |
| `www` | CNAME | dominio principale, oppure A/AAAA come sopra |

- Se esiste un record AAAA, deve puntare al VPS: Let's Encrypt prova prima IPv6.
- Ogni nome che vuoi servire (es. `www`) deve essere tra i domini del sito.
- Con Cloudflare in modalità proxy (nuvola arancione) il controllo vede gli IP di Cloudflare e si ferma:
  disattiva il proxy durante l'emissione.

Se il certificato non viene emesso durante la creazione del sito, il sito resta comunque online in HTTP.
Sistemati i DNS, usa **Aggiorna sito → Abilita / rinnova HTTPS**.

---

## Deploy e rollback

Ogni deploy crea una nuova cartella `releases/<data UTC>-<commit>` e non tocca quella in esecuzione:

1. `git fetch` e `reset --hard` sul branch configurato, pulizia completa dei file non tracciati;
2. `dotnet publish -c Release` in una cartella temporanea;
3. spostamento in `releases/`, permessi in sola lettura per il servizio;
4. cambio atomico del link `current` alla nuova release e riavvio del servizio;
5. health check per massimo 30 secondi.

Se l'health check fallisce, il tool mostra le ultime righe di log, **riporta `current` alla release
precedente**, riavvia e scarta la release difettosa. Il sito resta su con la versione di prima.

Vengono conservate le ultime 5 release (configurabile). Con **Rollback** puoi riattivare una di quelle,
per esempio se un bug emerge dopo il deploy.

Il riavvio comporta qualche secondo di indisponibilità: non è un deploy *zero-downtime*.

---

## Com'è organizzato il server

| Cosa | Dove |
| --- | --- |
| Descrizione dei siti (fonte di verità) | `/etc/deploydotnet/sites/<sito>.json` |
| Segreti (root, 0600) | `/etc/deploydotnet/env/<sito>.env` |
| Sorgenti (dell'utente SSH) | `/var/www/<sito>/src` |
| Release (root:dd-<sito>, sola lettura) | `/var/www/<sito>/releases/<data>-<commit>` |
| Release attiva | `/var/www/<sito>/current` → link a una release |
| Dati scrivibili dall'app | `/var/www/<sito>/shared` |
| HOME del servizio (chiavi Data Protection) | `/var/lib/deploydotnet/<sito>` |
| Utente di sistema | `dd-<sito>` (senza shell) |
| Servizio | `/etc/systemd/system/dd-<sito>.service` |
| nginx | `/etc/nginx/sites-available/<sito>.conf` (+ link in `sites-enabled`) |
| Certificato | `/etc/letsencrypt/live/<sito>/` |
| Deploy key del sito (dell'utente SSH, 0600) | `~/.ssh/deploydotnet/<sito>_ed25519` |
| Password amministrative di SQL Server e Redis (root, 0600) | `/etc/deploydotnet/secrets/` |

I file di systemd e nginx sono generati dal tool: le modifiche fatte a mano vengono sovrascritte da
**Rigenera configurazione** e da alcune operazioni (es. HTTPS).

Comandi utili sul server:
```bash
systemctl status dd-<sito>
journalctl -u dd-<sito> -f
sudo nginx -t
sudo certbot certificates
```

---

## Sicurezza

- **Host key fissata** al primo collegamento: se cambia, la connessione viene rifiutata.
- **Password sudo** solo in memoria, inviata a `sudo` tramite standard input e mai sulla riga di comando.
- **Script temporanei** caricati con permessi `0600` prima di scriverci dentro, eliminati dopo l'esecuzione.
- **Un utente di sistema per sito**, senza shell e senza permesso di scrittura sui file dell'app.
- **Sandboxing systemd** (`ProtectSystem=strict`, `NoNewPrivileges`, nessuna capability, filtro delle
  system call...): `systemd-analyze security dd-<sito>` restituisce circa 1.5 "OK".
  `MemoryDenyWriteExecute` è volutamente escluso: impedirebbe al JIT di .NET di funzionare.
- **Kestrel solo su loopback**, raggiungibile solo tramite nginx; virtual host di default che scarta i
  domini sconosciuti.
- **Firewall** `ufw` con solo SSH, HTTP e HTTPS; aggiornamenti di sicurezza automatici.
- **Password dei database** casuali (32 caratteri), conservate solo nel file dei segreti.
- **Database e Redis solo su localhost**; Redis con password.

---

## Risoluzione dei problemi

| Messaggio / sintomo | Causa e soluzione |
| --- | --- |
| La connessione viene rifiutata per host key diversa | Il server è stato reinstallato, oppure c'è un problema di sicurezza. Verifica l'impronta dalla console del provider, poi rimuovi e riaggiungi il profilo del server. |
| `Password change required but no TTY available` | Sulle immagini cloud la password dell'utente può essere scaduta. Entra una volta con `ssh utente@host` da terminale e cambiala. |
| `Impossibile ottenere i privilegi sudo` | Password sudo sbagliata per tre volte, oppure l'utente non è nel gruppo `sudo`. |
| `Permission denied (publickey)` / `Accesso al repository negato` | La deploy key non è tra quelle del repository: controlla in **Deploy key GitHub** che l'impronta corrisponda a quella su GitHub e che sia stata aggiunta al repository giusto (non al tuo account). |
| `Progetto non trovato: ...` | Il percorso del `.csproj` è sbagliato. Il messaggio elenca quelli presenti nel repo. Correggi da **Impostazioni** e fai **Deploy**. |
| `Nessun SDK X installato` / `dotnet-sdk-X non disponibile` | Rilancia il **Provisioning** selezionando quel canale. |
| `Health check fallito` | L'app non parte o non risponde entro 30 secondi. Le righe di log mostrate indicano il motivo (eccezione all'avvio, connection string mancante, porta fissata in `appsettings.json`...). La release precedente resta attiva. |
| `DNS non pronti per HTTPS` | Mancano i record A/AAAA o puntano altrove: vedi [HTTPS e DNS](#https-e-dns). |
| `... non è installato: installalo da Servizi` | Il sito usa un database (o Redis) che non c'è sul server: installalo dal menu **Servizi**. |
| `... è usato da: <siti>` alla disinstallazione | Rimuovi prima quei siti, oppure lascia installato il servizio. |
| Il sito risponde 502 | Il servizio è fermo o in crash: **Stato e log**. |
| Il sito non risponde affatto | DNS non ancora propagati, oppure firewall del provider che blocca le porte 80/443. |

---

## Limiti attuali

- I domini di un sito esistente non si possono ancora modificare dal menu.
- Le migrazioni del database non vengono eseguite dal tool (vedi [Preparare l'applicazione](#preparare-lapplicazione)).
- Nessun backup automatico dei database.
- Una sola versione per servizio alla volta; cambiare versione non migra i dati.
- Un sito esistente non si può ancora collegare a un database o a Redis dal menu: si fa alla creazione.
- SQL Server solo su server x86-64 (amd64).
- Il deploy riavvia il processo: pochi secondi di indisponibilità.
- Solo Ubuntu (apt, ufw, systemd).

---

## Sviluppo

Struttura del codice (`src/DeployDotNet`):

| Cartella | Contenuto |
| --- | --- |
| `Models/` | profilo del server, descrizione del sito, configurazione locale |
| `Infrastructure/` | sessione SSH/SFTP con gestione di sudo (`RemoteHost`), caricamento script, file di configurazione |
| `Services/` | provisioning, gestione dei siti (crea/deploy/rollback/rimuovi), registro dei siti sul server |
| `Templates/` | generazione del servizio systemd e del virtual host nginx |
| `Scripts/` | script bash eseguiti sul server (risorse incorporate nell'eseguibile) |
| `Ui/` | menu interattivi (Spectre.Console) |

Librerie: [Spectre.Console](https://spectreconsole.net) per i menu, [SSH.NET](https://github.com/sshnet/SSH.NET)
per SSH e SFTP.

```bash
dotnet build                                   # compila (gli avvisi sono errori)
dotnet run --project src/DeployDotNet          # avvia
dotnet publish src/DeployDotNet -c Release -r osx-arm64 -p:Version=1.1.0   # eseguibile singolo
```

---

## Pubblicare una nuova versione

Le release sono automatiche: il workflow [`.github/workflows/release.yml`](.github/workflows/release.yml)
parte quando si fa push di un tag di versione.

Prima del tag aggiorna [`CHANGELOG.md`](CHANGELOG.md) e `<Version>` in
[`DeployDotNet.csproj`](src/DeployDotNet/DeployDotNet.csproj) (la versione delle build locali), fai commit e push, poi:

```bash
git tag v1.1.0
git push origin v1.1.0
```

Il workflow:
1. compila un eseguibile singolo self-contained per **Windows x64** (su runner Linux) e per
   **macOS Apple Silicon** (su runner macOS, perché solo lì l'eseguibile viene firmato ad-hoc, come richiede Apple Silicon);
2. imposta la versione dal tag (`v1.0.0` → `1.0.0`), visibile con `deploydotnet --version`;
3. crea gli zip `deploydotnet-1.0.0-win-x64.zip` e `deploydotnet-1.0.0-osx-arm64.zip`, ciascuno con
   l'eseguibile e questo README, più `SHA256SUMS.txt`;
4. pubblica una GitHub Release con le note generate dai commit.

I tag con suffisso (es. `v1.1.0-beta.1`) diventano *pre-release*. Dalla scheda *Actions* → *Release* →
*Run workflow* puoi produrre gli zip come artifact senza creare una release (versione `0.0.0-ci.<numero>`).
