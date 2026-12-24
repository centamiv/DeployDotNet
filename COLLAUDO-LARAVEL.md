# Collaudo del supporto Laravel PHP (v13) su un VPS usa e getta

Tutto ciò che segue non è mai stato eseguito su un server vero. Le fasi 1-3 sono bloccanti: se una fallisce,
fermati e raccogli i dati della sezione [Se qualcosa fallisce](#se-qualcosa-fallisce).

**Usa un VPS vuoto, senza dati né siti veri.** I comandi segnati *server* vanno dati via SSH sul VPS, quelli
segnati *PC* in PowerShell.

## Esito parziale: ModelSpace su Ubuntu 26.04 (24/12/2026)

Provato chiamando i servizi dello strumento, senza passare dai menu, su un server con altri quattro siti .NET.

- [x] Provisioning PHP 8.5, FrankenPHP, Node.js, PostgreSQL 18, Redis; gli altri siti non si sono riavviati
- [x] FrankenPHP parte sotto la sandbox (nessun `203/EXEC`)
- [x] Laravel PHP (v13) in un monorepo, con pacchetto Composer locale e PostGIS
- [x] Scheduler, Horizon, worker `queue:work` con 2 processi, Reverb (evento consegnato attraverso nginx)
- [x] Migrazione fallita: release scartata; `/up` in errore: ritorno alla release precedente
- [x] Rollback manuale, cambio dominio, rimozione senza residui (anche in Redis)
- [x] HTTPS su dominio reale: certificato, redirect, cookie sicuri, evento Reverb ricevuto via `wss://`
- [x] Menu "Seed the database" (tasti simulati): singolo seeder, tutti, da zero, conferma sbagliata; pacchetti dev Composer sì/no
- [x] Octane con MariaDB (app di prova): stato in memoria, 2 worker di coda, seed con Faker, nuova release, ritorno automatico
- [x] Protezione con password su Laravel e .NET: credenziali, percorsi aperti, tentativi di aggiramento, Reverb, rinnovo del certificato
- [x] Due app dallo stesso repository con dati in comune (ModelSpace `apps/web` e `apps/admin`): database, chiave, file, HTTPS
- [ ] Altri menu interattivi e creazione guidata, SSR, Pulse, clone da GitHub, export/import, riavvio del server

## 0. Preparazione

- [ ] VPS con Ubuntu 26.04, amd64 o arm64, almeno 2 GB di RAM (meglio 4), porte 22, 80 e 443 aperte.
- [ ] Utente con `sudo` e chiave SSH funzionante.
- [ ] Due sottodomini con record A verso il VPS (nessun AAAA, se il VPS non usa IPv6), per esempio
      `laratest.example.com` e `larafull.example.com`. Nel resto del file sostituiscili con i tuoi.
- [ ] Un repository GitHub di prova con un'app Laravel PHP (v13). Per crearla (*PC*):

```powershell
composer create-project laravel/laravel laratest
```
```powershell
cd laratest
```
```powershell
composer require laravel/octane laravel/reverb laravel/horizon --ignore-platform-req=ext-pcntl --ignore-platform-req=ext-posix
```
```powershell
npm install
```

- [ ] Aggiungi in fondo a `routes/web.php`:

```php
Route::get('/ip', fn () => ['ip' => request()->ip(), 'https' => request()->secure(), 'url' => url('/')]);
Route::get('/job', function () {
    dispatch(function () { \Illuminate\Support\Facades\Log::info('COLLAUDO job eseguito'); });
    return 'job accodato';
});
```

- [ ] Aggiungi in fondo a `routes/console.php`:

```php
\Illuminate\Support\Facades\Schedule::call(fn () => \Illuminate\Support\Facades\Log::info('COLLAUDO scheduler'))->everyMinute();
```

- [ ] `composer.lock` e `package-lock.json` sono nel commit; il push su GitHub è fatto.
- [ ] Avvia lo strumento da questo branch (*PC*, dalla radice di DeployDotNet):

```powershell
dotnet run --project src/DeployDotNet
```

## 1. Provisioning (bloccante)

- [ ] **Provision server** → seleziona solo **Laravel** (deseleziona .NET) → PHP 8.4. Partiamo da 8.4 per provare poi il passaggio a 8.5.
- [ ] Termina con `Laravel runtime ready`, senza errori.
- [ ] **Server status** mostra PHP 8.4, FrankenPHP e Node.js 24.
- [ ] *Server*:

```bash
systemctl is-enabled frankenphp.service   # atteso: masked
sudo ss -ltnp '( sport = :80 )'           # atteso: solo nginx
getcap /usr/bin/frankenphp                # atteso: cap_net_bind_service=ep
php-zts -m | grep -E 'pdo_mysql|redis|intl|pcntl'
```

- [ ] Ripeti lo stesso provisioning: termina di nuovo senza errori.

## 2. Sito minimo, modalità classica (bloccante)

**Add site** → Laravel, nome `laratest`, cartella `.`, database **None**, Redis **no**, HTTPS **sì**, modalità
**Classic**, migrazioni sì, scheduler sì, 2 processi di coda, nessun extra.

- [ ] La creazione termina con `Done`.
- [ ] **Punto più a rischio**: FrankenPHP parte dentro la sandbox. *Server*:

```bash
systemctl is-active dd-laratest           # atteso: active
systemctl show dd-laratest -p NRestarts   # atteso: 0
sudo journalctl -u dd-laratest | grep -E '203/EXEC|not permitted'   # atteso: nessuna riga
```

- [ ] Tutti i processi sono attivi (web, scheduler, `queue-default@1` e `@2`):

```bash
systemctl list-units 'dd-laratest*'
```

- [ ] FrankenPHP ascolta solo su `127.0.0.1`:

```bash
sudo ss -ltnp | grep frankenphp
```

- [ ] `https://laratest.example.com` si apre nel browser, con stile e certificato valido.
- [ ] `/ip` mostra il tuo IP pubblico, `https: true` e un `url` che inizia con `https://`.
- [ ] Apri `/job`: entro pochi secondi compare `COLLAUDO job eseguito`. Lo scheduler scrive ogni minuto. *Server*:

```bash
sudo journalctl -u 'dd-laratest.*' --since '-3min' --no-pager | grep -Ei 'COLLAUDO|DONE'
```

- [ ] I file riservati non sono raggiungibili (atteso 404 per entrambi):

```bash
for p in .env prova.php; do curl -s -o /dev/null -w "$p %{http_code}\n" "https://laratest.example.com/$p"; done
```

## 3. Deploy falliti e rollback (bloccante)

Ogni prova: modifica l'app, push, **Deploy the latest version**.

- [ ] **Health check che fallisce.** In `AppServiceProvider::boot()` metti
      `if (! app()->runningInConsole()) throw new \Exception('collaudo rollback');`.
      Atteso: errore, `Rolling back to ...`, sito ancora online.
- [ ] **Migrazione che fallisce.** Togli la riga precedente e aggiungi una migrazione con `throw new \Exception('collaudo');` in `up()`.
      Atteso: `Preparing ... failed`, release scartata, sito mai interrotto.
- [ ] Togli anche quella: il deploy riesce.
- [ ] **Roll back to a previous release**: il sito risponde; poi un nuovo deploy riesce.
- [ ] Riavvia il VPS (`sudo reboot`): sito e processi tornano attivi da soli.

## 4. Sito completo: Octane, Horizon, Reverb

**Add site** → Laravel, nome `larafull`, stesso repository, database **MariaDB**, Redis **sì** (all'installazione
scegli **Cache and queues**), HTTPS sì, modalità **Octane**, Horizon sì, extra **Reverb**.
GitHub accetta una deploy key su un solo repository: ogni sito ha la sua, quindi aggiungi la nuova allo stesso repository.

- [ ] La creazione termina con `Done` e `systemctl list-units 'dd-larafull*'` mostra web, scheduler, `horizon` e `reverb` attivi.
- [ ] Nulla ascolta all'esterno a parte SSH e nginx:

```bash
sudo ss -ltnp | grep -vE '127\.0\.0\.|\[::1\]'
```

- [ ] Il sito si apre, `/ip` è corretto e `/job` viene eseguito da Horizon:

```bash
sudo journalctl -u dd-larafull.horizon --since '-3min' --no-pager | tail -20
```

- [ ] Il WebSocket passa da nginx. Atteso `101 Switching Protocols` e `pusher:connection_established`:

```bash
KEY="$(sudo sed -n 's/^REVERB_APP_KEY=//p' /etc/deploydotnet/env/larafull.env)"
curl -si --http1.1 -N -m 5 -H 'Connection: Upgrade' -H 'Upgrade: websocket' -H 'Sec-WebSocket-Version: 13' \
  -H 'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==' "https://larafull.example.com/app/$KEY" | tr -d '\000' | head -c 500
```

- [ ] I due siti convivono: `laratest` risponde ancora.

## 5. Menu del sito (su `larafull`)

- [ ] **Processes**: spegni Horizon e aggiungi un worker con 2 processi → **Apply the changes**. Il servizio `horizon` sparisce, i worker compaiono.
- [ ] **Processes**: accendi Pulse, che non è nell'app, e accetta il deploy. Atteso: errore `not in composer.lock`, impostazioni
      precedenti ripristinate, sito online.
- [ ] **Settings → Server mode**: da Octane a Classic e ritorno; il sito risponde ogni volta.
- [ ] **Environment variables**: cambia `APP_NAME` e salva. Viene proposto un deploy; dopo, il titolo della pagina è cambiato.
- [ ] **Run an artisan command**: `about` e `migrate:status` mostrano il loro output.
- [ ] **Status and logs**: funziona sia per tutti i processi sia per uno solo.

## 6. Passaggio a PHP 8.5

- [ ] **Provision server** → Laravel → PHP 8.5: chiede conferma perché coinvolge tutti i siti Laravel.
- [ ] `php-zts -v` mostra 8.5; entrambi i siti e i loro processi sono attivi.

## 7. Regressione .NET

- [ ] **Provision server** → solo .NET 10.0, poi crea un sito ASP.NET Core di prova (serve un terzo sottodominio, oppure HTTPS no e il file hosts).
- [ ] Deploy, rollback e modifica di una variabile funzionano; i siti Laravel restano attivi.

## 8. Esportazione e rimozione

- [ ] **Export sites to a file** per `larafull`, con le variabili.
- [ ] **Remove site** su `larafull`, cancellando anche il database. Atteso: nessun risultato da questi comandi (*server*):

```bash
systemctl list-units --all --no-legend 'dd-larafull*'
sudo find /etc/systemd/system /etc/nginx /etc/deploydotnet /var/www /var/lib/deploydotnet -name '*larafull*'
getent passwd dd-larafull
```

- [ ] **Restore / import sites from a file**: `larafull` torna online, con gli stessi processi.
- [ ] Il file esportato contiene segreti in chiaro: cancellalo a fine prova.

## Se qualcosa fallisce

Annota la fase e copia le ultime righe mostrate dallo strumento. Poi, sul *server*, sostituendo il nome del sito:

```bash
SITE=laratest
{ systemctl status "dd-$SITE" "dd-$SITE.*" --no-pager -n 0
  sudo journalctl -u "dd-$SITE" -u "dd-$SITE.*" -n 150 --no-pager
  systemctl cat "dd-$SITE"
  sudo nginx -t
  dpkg -l | grep -E 'frankenphp|php-zts-cli|nodejs'
} > ~/collaudo.txt 2>&1
```

Rileggi `collaudo.txt` prima di condividerlo: i log dell'app possono contenere dati riservati. **Non** incollare i file di `/etc/deploydotnet/env/`.

## Non coperto

Inertia SSR, Pulse e Nightwatch funzionanti (servono i pacchetti e un account Nightwatch), Mercure, SQL Server con Laravel,
pacchetti Composer privati, carico elevato.

## Pulizia

- [ ] Elimina il VPS, i record DNS, le deploy key su GitHub e il repository di prova. Poi cancella questo file, che non è nel commit.
