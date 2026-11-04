# eHealth Kerala stand-in

A small web service that plays eHealth Kerala in the local demo, so the TriageHub ↔ eHealth connection can be seen without real data (ADR 0012, revision of 5 Nov 2026; ADR 0017 §1). Synthetic data only (ADR 0008). It keeps everything in memory, so a restart forgets what it received. It is not the real eHealth system, which has no public specification.

`docker compose up --build` starts it as the `ehealth` service. Its page is at http://localhost:8090 (from a phone on the same Wi-Fi: `http://<Mac's Wi-Fi address>:8090`).

## What it answers

| Call | What it does |
|---|---|
| `POST /fhir/Patient/_search` (form: `_content=<text>`) | Searches the synthetic directory: exact UHID, part of a name, or 4+ digits of a phone. Returns a FHIR `Bundle` of `Patient` resources. The text is in the body, so it never shows in a URL or an access log. |
| `POST /fhir/Bundle` | Receives a visit summary (FHIR `Bundle`). `Bundle.identifier` is TriageHub's summary id: the first post returns 201, a resend 200 with the same record. Every resource must name the same patient by UHID. |
| `GET /fhir/Bundle/{id}` | One received bundle, as JSON. |
| `GET /` | What it received (each summary rendered, plus the raw JSON), the outage switch, and the directory to search. `/?live` refreshes every 5 s. |
| `GET /patients/{uhid}` | The page TriageHub's "Open in eHealth" opens. |
| `POST /outage` (form: `mode=normal\|slow\|down`) | Slow answers after 5 s; down answers 503. |

## Demo, step by step

1. Open http://localhost:8080 (TriageHub) and http://localhost:8090 (stand-in) side by side.
2. **Prefill:** on registration, search `SYN-KL-0007` or `Pillai`. The eHealth match fills the name, age, sex and phone.
3. **Outage never blocks:** on the stand-in page press **Down (503)** (or run `docker compose stop ehealth`). Search again: TriageHub shows its own matches and says eHealth did not answer. Register the patient anyway; the UHID can be linked later. Press **Normal** after.
4. **Visit summary:** record a disposition for a patient with a UHID. Within about 5 seconds the summary appears on the stand-in page (press "Refresh every 5 s" first). Open "Raw FHIR JSON" to show the bundle.
5. **Open in eHealth:** in the patient view, the link opens that patient's page on the stand-in.

## Settings (API side)

`Ehealth__Adapter` = `Http` (compose default) or `Fake` (in-process fakes; tests). `Ehealth__BaseUrl` is where the API reaches it (`http://ehealth:8080/` inside compose); `Ehealth__PublicBaseUrl` is what a browser opens (`EHEALTH_PUBLIC_URL` in `.env`, default `http://localhost:8090/`).
