# TriageHub on Azure: files only, never deployed

**These files have never been run against Azure.** Nobody has signed in, deployed or done a trial run with them. They compile, they pass the linter, and the script of one job was run against a local PostgreSQL 18. Expect to fix something on a first real deployment. The list "Not proven" below says where to look first.

Every part costs money from the minute it exists. No workflow in this repository can deploy them.

## What it makes

Bicep is Azure's language for describing servers in a file. `main.bicep` describes these parts:

| Part of the product | Azure service | File |
|---|---|---|
| Web app (nginx, the only public door, HTTPS) | Container Apps | `apps.bicep` |
| API (reachable from inside only, one copy) | Container Apps | `apps.bicep` |
| Database roles and tables, started by a person | Container Apps jobs | `jobs.bicep` |
| PostgreSQL 18, no public address, 35 days of backups | Azure Database for PostgreSQL, Flexible Server | `database.bicep` |
| Passwords and connection strings | Key Vault, read with a managed identity (a login without a password) | `platform.bicep` |
| Our three images | Container Registry | `platform.bicep` |
| Private network and its name lookup | Virtual Network, private DNS zone | `network.bicep` |
| Logs, two alerts by mail, a budget with mails | Log Analytics, Azure Monitor, Cost Management | `monitoring.bicep` |

```mermaid
flowchart LR
  Visitor[Browser] -->|HTTPS| Web[web: nginx]
  subgraph Net[Private network]
    Web -->|TCP 8080| Api[api]
    Api --> Db[(PostgreSQL 18)]
    Jobs[jobs: roles, migrate] --> Db
  end
  Vault[Key Vault] -.->|passwords| Api
  Vault -.-> Jobs
  Api -.->|logs| Logs[Log Analytics] -->|mail| Operator
```

## Check the files (free, no account)

```bash
deploy/azure/check.sh
```

It fetches the official Bicep tool once, compares its checksum, then builds, lints and checks our own rules (for example: the database has no public address). CI runs the same script on every change.

## If somebody deploys it one day

This part is a plan, **not tried**. It needs an Azure subscription with a payment method, the Azure CLI, Docker, and the right to assign roles (Owner, or User Access Administrator with Contributor).

1. Copy `example.bicepparam` to `my.bicepparam` beside it. Fill in the mail address, the budget, its first month and the commit id. At a later deployment, set `budgetStart` to the current month: Azure may refuse an old one. Do not commit it.
2. Make five passwords, for `TH_DB_ADMIN_PASSWORD`, `TH_DB_OWNER_PASSWORD`, `TH_DB_APP_PASSWORD`, `TH_DB_SYSTEM_PASSWORD` and `TH_DB_ANALYST_PASSWORD`. Use `echo "Aa1-$(openssl rand -hex 24)"`: Azure asks for capital letters, small letters and numbers, and many other signs could break a connection string. Put them in a password safe and in the environment of your shell. Use the same five at every deployment.
3. Look first, then deploy the base:
   ```bash
   az group create --name triagehub --location centralindia
   az deployment group what-if --resource-group triagehub --parameters my.bicepparam
   az deployment group create --resource-group triagehub --parameters my.bicepparam
   ```
4. Put the images in the registry that the deployment printed. The computer in Azure is `linux/amd64`:
   ```bash
   az acr login --name REGISTRY
   docker build --platform linux/amd64 -f deploy/api/Dockerfile -t REGISTRY.azurecr.io/triagehub-api:COMMIT --push .
   docker build --platform linux/amd64 -f deploy/web/Dockerfile -t REGISTRY.azurecr.io/triagehub-web:COMMIT --push .
   docker build --platform linux/amd64 -f deploy/migrate/Dockerfile -t REGISTRY.azurecr.io/triagehub-migrate:COMMIT --push .
   az acr import --name REGISTRY --source docker.io/library/postgres:18-alpine --image postgres:18-alpine
   ```
5. Set `stage` to `jobs` and deploy again. Then start the two jobs, one after the other. Wait for "Succeeded" each time:
   ```bash
   az containerapp job start --resource-group triagehub --name triagehub-roles
   az containerapp job start --resource-group triagehub --name triagehub-migrate
   ```
6. Set `stage` to `apps` and deploy again. The deployment prints the web address. `/health/ready` must answer `Healthy`.
7. The database is empty: no hospital and no administrator. These files do not make the first ones. `deploy/server/setup.sh` makes them on a server of your own ([guide, step 5](../../docs/server-guide.md)); on Azure its SQL would need a job of its own.

**A new version:** push the images with the new commit id, deploy with `stage` = `jobs`, run `triagehub-migrate`, then deploy with `stage` = `apps`. A deployment with a smaller stage does not remove what is there.

**Restore:** Azure restores to a **new** server. These files always use the address of the server that they make, so a restore needs a change in `main.bicep` first.

**Stop paying:** delete the whole group with `az group delete --name triagehub`. Treat the database as gone. Azure may keep a deleted server's backup for [five days](https://learn.microsoft.com/en-us/azure/postgresql/backup-restore/how-to-restore-deleted-server). The key vault stays for 90 days as a deleted vault and keeps its name, so a new deployment into a group with the same name fails. Use another group name, or bring the vault back first with `az keyvault recover`.

## What it costs

Prices are the public list prices for Central India in US dollars, without tax, read on 25 December 2026 from the [Azure Retail Prices API](https://prices.azure.com/api/retail/prices?$filter=armRegionName%20eq%20'centralindia'%20and%20serviceName%20eq%20'Azure%20Database%20for%20PostgreSQL'). A month is 730 hours. They are not a quote.

| Part | List price | A month, always on |
|---|---|---|
| Database computer, B2s | 0.098 an hour | about 72 |
| Database disk, 32 GB | 0.131 a GB a month | about 4 |
| Container Registry, Basic | 0.1666 a day | about 5 |
| Web and API, 0.75 processor and 1.5 GB of memory together | 0.000024 a processor second in use, 0.000003 when idle; 0.000003 a GB second | about 18 when idle all month, about 59 when busy all month, before the [free monthly amount](https://learn.microsoft.com/en-us/azure/container-apps/billing). A second web copy under load, and 0.40 for a million requests, come on top |
| Log Analytics | first 5 GB a month free, then 3.22 a GB | depends on the logs; capped at 1 GB a day |
| Key Vault | 0.03 for 10,000 calls | small |
| Two alerts | 0.30 and 0.15 a month | under 1 |
| Private DNS zone | 0.50 a month | under 1 |
| Public addresses and load balancer of the apps' network | costs money ([Microsoft says so](https://learn.microsoft.com/en-us/azure/container-apps/custom-virtual-networks)); price not looked up | not known |
| Extra backup space, data sent out | costs money | not known |

The budget sends a mail when half is spent, and one when Azure's forecast for the month passes 90 percent. **It does not stop anything.** B2s is a trial size. A hospital needs a larger server and a second one in another building (`databaseSku`, `databaseHighAvailability`), and that costs several times more.

## Not proven

- **The visitor's address.** Sign-in tries are counted per address, 10 a minute. nginx and the API believe the address only from two inside ranges (`apps.bicep`). If Azure's door uses another range, all visitors count as one and staff see "too many requests". Check this first.
- **The first deployment of `jobs` and `apps`.** The identity gets its rights during `base`. Azure can need some minutes before the rights work.
- **The order of a new version.** The old API runs until the new one is ready, so for a short time two copies run, and a live update can miss some screens. They catch up at their next refresh.
- **The rights of the database administrator.** The roles job was run locally as an administrator who is not a superuser, but PostgreSQL's vector extension was already there. Azure lets its administrator create it after the server allows it (`azure.extensions`).

## Left out on purpose

- **The key vault can be reached from the internet**, and so can the registry. Both ask for a sign-in. The API and the jobs get their secrets through one identity that the code inside them cannot use; the public web app has an identity of its own, for its image only. Microsoft's page on [secrets](https://learn.microsoft.com/en-us/azure/container-apps/manage-secrets) does not say how a closed vault works with Container Apps.
- **Whoever can change this group can read its secrets**, as on any such setup. Keep that list short.
- **No traces.** The product can send them (`Telemetry__OtlpEndpoint`), but Azure's collector for Container Apps is a preview.
- **No web firewall, no own domain name, no second region.**
- **No link to eHealth and no AI.** A built-in stand-in answers for eHealth, and AI is off, as in a plain start.
