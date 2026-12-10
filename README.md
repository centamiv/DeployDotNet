# DeployDotNet

Tool da riga di comando (menu interattivo) per fare **provisioning** di un VPS Ubuntu e
**deploy** di applicazioni ASP.NET Core / Blazor (.NET 10 / 11), con database opzionale.

Il tool si collega al VPS via SSH (chiave privata) con un utente che ha `sudo`;
il VPS scarica i sorgenti da GitHub e compila sul server.

## Avvio

```bash
dotnet run --project src/DeployDotNet
```

Configurazione locale (solo i profili dei server): `~/.config/deploydotnet/config.json`.

## Menu

- **Server**: aggiungi/rimuovi profili, connessione (host key fissata al primo accesso).
- **Provisioning server**: nginx, SDK .NET (apt: archivio Ubuntu → PPA `dotnet/backports`),
  ufw (SSH + HTTP/HTTPS), certbot, unattended-upgrades, PostgreSQL/MariaDB opzionali.
- **Aggiungi sito**: utente di sistema, clone del repo, database + connection string,
  unit systemd, virtual host nginx, primo deploy, certificato Let's Encrypt.
- **Aggiorna sito**: deploy, rollback, riavvio, stato/log, variabili d'ambiente,
  cambio branch, HTTPS, rigenerazione configurazione.
- **Rimuovi sito**: servizio, nginx, file, utente, opzionalmente database e certificato.

## Come è organizzato il server

| Cosa | Dove |
| --- | --- |
| Manifest dei siti (fonte di verità) | `/etc/deploydotnet/sites/<sito>.json` |
| Segreti / variabili d'ambiente (root, 0600) | `/etc/deploydotnet/env/<sito>.env` |
| Sorgenti (di proprietà dell'utente SSH) | `/var/www/<sito>/src` |
| Release pubblicate (root:dd-<sito>, sola lettura) | `/var/www/<sito>/releases/<data>-<commit>` |
| Release attiva (symlink, swap atomico) | `/var/www/<sito>/current` |
| Dati scrivibili dall'app (`DEPLOY_SHARED_PATH`) | `/var/www/<sito>/shared` |
| HOME dell'app (chiavi Data Protection) | `/var/lib/deploydotnet/<sito>` |
| Servizio systemd | `dd-<sito>.service` |
| nginx | `/etc/nginx/sites-available/<sito>.conf` |

## Pratiche Microsoft applicate

Basate su *Host ASP.NET Core on Linux with Nginx*:

- Kestrel solo su `127.0.0.1:<porta>`, nginx come reverse proxy con header `X-Forwarded-*`
  e supporto WebSocket (Blazor Server / SignalR, `proxy_buffering off`).
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`: l'app vede schema e IP client corretti.
- Servizio systemd con `Restart=always`, `KillSignal=SIGINT`, utente dedicato senza shell,
  sandboxing (`systemd-analyze security` → 1.5 OK; niente `MemoryDenyWriteExecute`, che rompe il JIT).
- Virtual host nginx di default che scarta le richieste per host non configurati (`return 444`).
- `dotnet publish -c Release`; SDK fissato al canale scelto con `global.json` se il repo non lo ha.
- Chiavi Data Protection persistite nella HOME del servizio (sopravvivono a deploy e riavvii).
- Segreti fuori dal repository, in `EnvironmentFile` leggibile solo da root
  (es. `ConnectionStrings__DefaultConnection`).
- Deploy a release con health check e rollback automatico se l'app non risponde.

## Testato su

Ubuntu 26.04 LTS (nginx 1.28, PostgreSQL), .NET SDK 10.0 (archivio Ubuntu) e 11.0 (PPA `dotnet/backports`):
provisioning ripetuto, creazione sito Blazor Server con database, WebSocket, deploy, deploy rotto
con rollback automatico, rollback manuale, variabili d'ambiente, due siti affiancati, rimozione.

## Requisiti

- Ubuntu 22.04+ sul VPS, utente SSH con `sudo` (con o senza password).
- L'utente SSH sul VPS deve poter clonare il repo (deploy key in `~/.ssh` del VPS, oppure repo pubblico).
- Per HTTPS: i record DNS dei domini devono già puntare al VPS.
