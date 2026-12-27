# YALA

YALA - Yet Another List App

YALA is a small, self-hosted grocery list for one or more households. Each household has an independent catalog, list, stores, prices, and purchase history. Anyone in a household can manage it.

The shopping list is the home screen. Familiar items stay in the catalog, so you can add them again without recreating them.

See [the roadmap and progress tracker](docs/ROADMAP.md) for shipped features and planned work.

## Run with Docker Compose

Docker Compose runs one ASP.NET Core container and stores the SQLite database, uploaded images, and Identity signing keys in one persistent volume. It publishes host port 8081 for direct access or a reverse proxy.

```sh
docker compose up -d --build
docker compose ps
```

Open `http://127.0.0.1:8081` locally, or configure a reverse proxy to send HTTPS traffic to the host on port 8081. On first launch, create the first username, password, and household. Public registration closes once that account exists. Administrators can create additional local accounts. Household members can add existing YALA users to their household.

The container listens on port `8080`. The named volume `yala-data` is mounted at `/data` and contains:

```text
/data/yala.db
/data/images/
/data/keys/
```

YALA applies committed EF Core migrations at startup. It exposes `/health` for container and proxy health checks.

### Deploy from Git with Dockhand

Create a Dockhand Git stack for `https://github.com/GaryJS3/YALA`, tracking branch `main`. Set the Compose file path to `compose.yaml` and the context directory to the repository root (`.`). The Compose service builds from the root `Dockerfile`, uses `pull_policy: build`, and disables build cache.

In the Git stack's deploy options, enable **Build images on deploy**. Dockhand keeps this setting per stack and otherwise may run Compose without `--build`; the Compose file cannot enable that Dockhand option by itself. New commits in the stack directory then trigger a deployment with a fresh image build. Enable **Force redeployment** only if unchanged commits should also redeploy on every scheduled or webhook sync. See the [Dockhand Git integration guide](https://dockhand.pro/manual/).

### Reverse proxy

YALA expects TLS to terminate at the reverse proxy. Set `YALA_TRUSTED_PROXIES` in the Compose environment to the IP address of the proxy as seen by the container. A same-host proxy may appear as the Docker bridge gateway. For multiple possible immediate peers, provide a comma-separated list of their stable IP addresses. Only trust peers that overwrite `X-Forwarded-Proto` and restrict direct access to the container. Loopback is trusted by default. Verify that setup and login return to the HTTPS origin. See [ASP.NET Core proxy configuration](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0).

Once the proxy forwards HTTPS correctly, set `YALA_HTTPS_HOST` to the public DNS name alone, for example `lists.example.com`. YALA redirects plain HTTP to that host on port 443 before authentication, preserves paths and query strings, and sends HSTS on HTTPS. The container's `http://127.0.0.1:8080/health` probe remains available. Leave the setting empty for local HTTP development. Check for redirect loops after changing the proxy address.

For Caddy, use the following configuration.

```caddyfile
lists.example.com {
    reverse_proxy 127.0.0.1:8081
}
```

The interactive grocery screens run in WebAssembly and call the HTTP API. For Nginx, proxy the `Host`, `X-Forwarded-For`, and `X-Forwarded-Proto` headers. For a proxy on the same host, bind the published port to loopback with `127.0.0.1:8081:8080` in Compose. Restrict access to the backend port at the host firewall if the proxy runs on a separate machine.

### Back up and restore

Stop YALA before copying its volume so SQLite has flushed its write-ahead log. The backup includes the database, images, and persistent Identity keys.

```sh
docker compose stop yala
mkdir -p backups
docker run --rm -v yala-data:/data -v "$PWD/backups:/backup" alpine \
  tar -czf /backup/yala-data-$(date +%F).tar.gz -C /data .
docker compose start yala
```

To restore, stop YALA, extract the chosen backup into the `yala-data` volume, then start it again. Keep a copy of the current volume until the restored list has been checked.

### Upgrade

Back up `/data` before upgrading. Then rebuild and start the container:

```sh
docker compose up -d --build
docker compose logs --tail=100 yala
curl --fail http://127.0.0.1:8081/health
```

Database migrations run as part of startup. Keep the same `yala-data` volume between versions.

## Local development

Use a serviced .NET 10 SDK and ASP.NET Core runtime (10.0.16 or newer in the 10.0 line). Rebuild container images with fresh base images when upgrading.

```sh
dotnet tool restore
dotnet restore YALA.slnx
dotnet build YALA.slnx
dotnet test YALA.slnx
node --test tests/barcode-scanner.test.mjs
node --test tests/connectivity.test.mjs
dotnet run --project src/YALA/YALA.csproj
```

The first visit to the local address shows first-run setup. Outside Docker, YALA stores its database and data-protection keys in the operating system's local application data directory under `YALA`. Set `YALA_DATA_DIR` to use a different directory; the database filename remains `yala.db`.

Create a migration when the EF model changes:

```sh
dotnet ef migrations add DescribeTheChange --project src/YALA/YALA.csproj --output-dir Data/Migrations
```

Migrations are applied automatically at startup. For a local manual update, run:

```sh
dotnet ef database update --project src/YALA/YALA.csproj
```

## Application structure and offline changes

YALA checks the running build against `/api/version` at startup, when it regains focus or connectivity, and once a minute while visible and online. A changed build triggers a full reload once it is safe. Finish or cancel open editors and let pending changes sync. Changes in other households on this device, rejected edits, and unreadable queues also postpone the update. YALA checks again within five seconds once those blockers clear. The first deployment with this feature requires an existing client to load the new page once.

The active grocery pages and reusable UI components live in `src/YALA.Client` and run in WebAssembly. The server hosts the static layout, account/setup pages, HTTP API, and database services. API request contracts and shopping-list grouping are shared with the client. Tests exercise the production client against HTTP endpoints, render the active Home component, and dispatch its quick-add events.

Each browser tab remembers its household independently. API reads, writes, and image uploads use that selection. Cached lists and queued changes are scoped to their original user and household. Network failures queue list changes; rejected HTTP requests display an error. Reconnecting or choosing **Sync now** retries pending changes for the current household. Rejected saved changes have separate Retry and Discard controls and do not block later changes. Logging out clears cached identity, lists, and pending changes from that browser.

Older queued changes without household/user metadata are retained with a notice and are never automatically replayed. Check the list and re-add missing items before dismissing that notice.

List requests from the current client can be retried safely after a response is lost. A queued **Clear checked** only clears rows that are still checked as they were when you pressed it. Older saved clear requests need to be reviewed and cleared again from the list.

Open the list online before shopping offline. Adds, quantity changes, store assignment, checks, removals, and clearing the cart appear locally and survive a reload once the app and list have been cached. Reconnecting resolves typed names against the household catalog, so an alias or barcode may merge with an existing row. Quantity changes apply to the current shared quantity. Checking and unchecking set an explicit state. If someone removed the item, review the rejected change before adding it again. Sync every household before logging out. Logging out discards pending changes on this device.

## What works today

- Initial local account and household setup, login, logout, and remember-me.
- Android installation. Open YALA over HTTPS in Chrome, tap your account initial, then choose **Install YALA** under **Your account**. If Chrome doesn't offer a prompt, the button shows manual installation steps.
- Administrator-only account creation with optional household access, password reset, and guarded account deletion. Select your account initial to change your own password or manage two-factor authentication.
- Multiple independent households, a visible household switcher, a separately saved default, household member management, rename/archive/restore, and per-household category settings.
- Quick add, search, favorites, recent and frequent purchases, fractional quantities, checked items, and clear-checked purchase history.
- Catalog editing, categories, favorites, archive/restore, aliases, exact product variants, multiple barcodes, optional item/product images, and camera/manual barcode lookup.
- Household-specific stores with dedicated detail pages, custom ordering, generic and variant-specific offers, aisle notes, and preserved manual price history with last and average prices.
- Items and Stores list views without duplicating shopping-list rows. Store assignment remains separate from store availability.
- Offline list editing, household-scoped queued changes, and reconnection sync.

Images are limited to JPEG, PNG, or WebP files up to 4 MB. Camera scanning requires HTTPS (or localhost), camera permission, and a browser with camera access; manual barcode entry is always available. Product lookup queries the four Open Facts databases and UPCitemdb, then merges the richest available result. Lookup services receive the barcode and the server's public IP address.

## Data and privacy

Identity accounts are global to one YALA installation. Catalog, shopping, store, price, and purchase records belong to one household. Application queries and composite SQLite foreign keys enforce that boundary. There are no household roles: every member can manage that household.

YALA does not seed grocery items or stores. Each new household receives its own set of default categories. There is no SMTP, external identity provider, or open registration after initial setup.
