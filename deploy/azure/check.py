"""Rules that the Bicep linter does not know, read from the compiled template. check.sh runs it."""

import json
import re
import sys

found = {}
password_takers = set()


def collect(template):
    resources = template["resources"]
    for resource in resources if isinstance(resources, list) else resources.values():
        if resource.get("existing"):
            continue
        if resource["type"] == "Microsoft.Resources/deployments":
            inner = resource["properties"]["template"]
            collect(inner)
            kinds = {r["type"] for r in (inner["resources"] if isinstance(inner["resources"], list) else inner["resources"].values())}
            if "securestring" in {p["type"] for p in inner.get("parameters", {}).values()}:
                password_takers.update(kinds)
        else:
            found.setdefault(resource["type"].split("/", 1)[1], []).append(resource)


collect(json.load(open(sys.argv[1])))
failed = False


def rule(text, holds):
    global failed
    failed |= not holds
    print(("  ok    " if holds else "  FAIL  ") + text)


apps = found["containerApps"]
api = next(a for a in apps if a["name"] == "api")
others = [a for a in apps if a is not api]
database = found["flexibleServers"][0]["properties"]
everything = json.dumps(found)

rule("the database has no public address", database["network"]["publicNetworkAccess"] == "Disabled")
rule("PostgreSQL 18, backups kept 35 days", (database["version"], database["backup"]["backupRetentionDays"]) == ("18", 35))
rule("the API is not reachable from outside", api["properties"]["configuration"]["ingress"]["external"] is False)
rule("one API copy, always on", api["properties"]["template"]["scale"] == {"minReplicas": 1, "maxReplicas": 1})
rule("every public app refuses plain http", all(a["properties"]["configuration"]["ingress"]["allowInsecure"] is False for a in others))
rule("no registry password", found["registries"][0]["properties"]["adminUserEnabled"] is False)
rule("no demo or development switch", not re.search(r"Demo__|Dev__|'Development'|\"Development\"", everything))
rule("AI is off", "'Ai__Mode', 'value', 'Off'" in str(api["properties"]["template"]["containers"][0]["env"]))
runs_code = {"Microsoft.App/containerApps", "Microsoft.App/jobs"}
rule("no app or job is given a password directly", password_takers and not password_takers & runs_code)
web = json.dumps(others)
rule("the public web app has no right on the key vault", "webIdentityId" in web and "keyVaultUrl" not in web and "'identityId'" not in web)
rule("no container can use its identity", all(a["properties"]["configuration"]["identitySettings"][0]["lifecycle"] == "None" for a in apps + found["jobs"]))
outside_vault = json.dumps({kind: r for kind, r in found.items() if not kind.startswith("vaults")})
rule("database passwords are handed out by the key vault only", "Password=" not in outside_vault and "Password=" in everything)
sys.exit(failed)
