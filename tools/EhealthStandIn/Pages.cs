using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TriageHub.EhealthStandIn;

/// <summary>
/// The stand-in's two plain pages: what it received (each summary rendered and as raw JSON), the outage switch and the
/// directory; and one patient's page, the target of TriageHub's "Open in eHealth" link. Every value is HTML-encoded; no script.
/// </summary>
internal static class Pages
{
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly HtmlEncoder Html = HtmlEncoder.Default;

    private const string Style = """
        :root { color-scheme: light dark; --ink: #1b2a2f; --muted: #5b6b70; --line: #d5dddf; --band: #0f5c5a; --card: #ffffff; --page: #f3f6f6; --on: #0f5c5a; }
        @media (prefers-color-scheme: dark) { :root { --ink: #e4ecec; --muted: #9fb0b2; --line: #33474a; --band: #0b3f3e; --card: #172426; --page: #0f1a1b; --on: #5fc2bd; } }
        * { box-sizing: border-box; }
        body { margin: 0; font: 15px/1.45 system-ui, -apple-system, "Segoe UI", sans-serif; color: var(--ink); background: var(--page); }
        header { background: var(--band); color: #fff; padding: 14px 16px; }
        header h1 { margin: 0; font-size: 19px; }
        header p { margin: 4px 0 0; font-size: 13px; opacity: .85; }
        main { max-width: 980px; margin: 0 auto; padding: 16px; }
        h2 { font-size: 16px; margin: 24px 0 8px; }
        .card { background: var(--card); border: 1px solid var(--line); border-radius: 8px; padding: 12px 14px; margin: 0 0 10px; }
        .meta { color: var(--muted); font-size: 13px; }
        dl { display: grid; grid-template-columns: max-content 1fr; gap: 2px 14px; margin: 8px 0; }
        dt { color: var(--muted); }
        dd { margin: 0; }
        pre { overflow-x: auto; font-size: 12px; background: var(--page); padding: 8px; border-radius: 6px; }
        table { border-collapse: collapse; width: 100%; background: var(--card); }
        th, td { text-align: left; padding: 6px 8px; border-bottom: 1px solid var(--line); font-size: 14px; }
        form { display: inline; }
        button { font: inherit; padding: 6px 12px; border-radius: 6px; border: 1px solid var(--line); background: var(--card); color: var(--ink); cursor: pointer; }
        button[aria-pressed="true"] { border-color: var(--on); outline: 2px solid var(--on); font-weight: 600; }
        a { color: var(--on); }
        code { font-size: 13px; }
        """;

    public static string Home(StandInState state, bool live, DateTimeOffset now)
    {
        var page = new StringBuilder();
        var received = state.Received;
        page.Append("<h2>Answering as</h2><p>");
        foreach (var mode in Enum.GetValues<OutageMode>())
        {
            page.Append($"""<form method="post" action="/outage"><button name="mode" value="{mode.ToString().ToLowerInvariant()}" aria-pressed="{(state.Mode == mode ? "true" : "false")}">{Describe(mode)}</button></form> """);
        }

        page.Append("""</p><p class="meta">Switch to slow or down, then register a patient in TriageHub: registration carries on and says eHealth did not answer.</p>""");
        page.Append($"""<h2>Visit summaries received ({received.Count})</h2><p class="meta">Newest first. {(live ? "Refreshing every 5 s. <a href=\"/\">Stop</a>" : "<a href=\"/?live\">Refresh every 5 s</a>")}</p>""");
        if (received.Count == 0)
        {
            page.Append("""<p class="card">None yet. Record a disposition in TriageHub; its summary arrives within a few seconds.</p>""");
        }

        foreach (var summary in received)
        {
            page.Append(Summary(summary));
        }

        page.Append("""<h2>Synthetic patient directory</h2><p class="meta">Search TriageHub registration by UHID, part of a name or part of a phone.</p><table><thead><tr><th>UHID</th><th>Name</th><th>Sex</th><th>Age</th><th>Phone</th></tr></thead><tbody>""");
        foreach (var person in SyntheticDirectory.People)
        {
            page.Append($"""<tr><td><a href="/patients/{Url(person.Uhid)}">{E(person.Uhid)}</a></td><td>{E(person.Name)}</td><td>{E(person.Gender)}</td><td>{person.AgeYears}</td><td>{E(person.Phone ?? "none")}</td></tr>""");
        }

        page.Append("</tbody></table>");
        return Layout("eHealth Kerala stand-in", page.ToString(), now, live);
    }

    public static string Patient(string uhid, StandInState state, DateTimeOffset now)
    {
        var page = new StringBuilder("""<p><a href="/">All summaries</a></p>""");
        if (SyntheticDirectory.Find(uhid) is { } person)
        {
            page.Append($"""<div class="card"><dl><dt>UHID</dt><dd>{E(person.Uhid)}</dd><dt>Name</dt><dd>{E(person.Name)}</dd><dt>Sex</dt><dd>{E(person.Gender)}</dd><dt>Age</dt><dd>{person.AgeYears}</dd><dt>Phone</dt><dd>{E(person.Phone ?? "none")}</dd></dl></div>""");
        }
        else
        {
            page.Append($"""<p class="card">{E(uhid)} is not in the synthetic directory; summaries sent for it are still kept below.</p>""");
        }

        var mine = state.Received.Where(r => r.Uhid.Equals(uhid, StringComparison.OrdinalIgnoreCase)).ToList();
        page.Append($"<h2>ED visit summaries from TriageHub ({mine.Count})</h2>");
        foreach (var summary in mine)
        {
            page.Append(Summary(summary));
        }

        return Layout($"Patient {uhid}", page.ToString(), now, live: false);
    }

    private static string Describe(OutageMode mode) => mode switch
    {
        OutageMode.Normal => "Normal",
        OutageMode.Slow => "Slow (5 s)",
        _ => "Down (503)",
    };

    /// <summary>One summary: the visit as a person reads it, then the bundle exactly as received.</summary>
    private static string Summary(ReceivedSummary summary)
    {
        var resources = (summary.Bundle["entry"] as JsonArray ?? []).Select(e => e?["resource"]).OfType<JsonObject>().ToList();
        var encounter = resources.FirstOrDefault(r => Text(r["resourceType"]) == "Encounter");
        var zone = resources.FirstOrDefault(r => Text(r["code"]?["text"]) == "Triage zone");
        var vitals = resources.Where(r => Text(r["category"]?[0]?["coding"]?[0]?["code"]) == "vital-signs")
            .Select(r => $"{Text(r["code"]?["coding"]?[0]?["display"])} {r["valueQuantity"]?["value"]} {Text(r["valueQuantity"]?["unit"])}".Trim()).ToList();
        var diagnosis = resources.Where(r => Text(r["resourceType"]) == "Condition").Select(r => Text(r["code"]?["text"])).FirstOrDefault();

        var card = new StringBuilder($"""<article class="card"><div class="meta">{E(summary.Id)} · received {When(summary.ReceivedAt)} · summary id <code>{E(summary.SummaryId)}</code></div><dl>""");
        Row(card, "UHID", $"""<a href="/patients/{Url(summary.Uhid)}">{E(summary.Uhid)}</a>""");
        Row(card, "Arrived", E(When(Text(encounter?["period"]?["start"]))));
        Row(card, "Disposition", $"{E(Text(encounter?["hospitalization"]?["dischargeDisposition"]?["coding"]?[0]?["code"]) ?? "not given")} at {E(When(Text(encounter?["period"]?["end"])))}");
        Row(card, "Final zone", E(Text(zone?["valueCodeableConcept"]?["coding"]?[0]?["code"]) ?? "not given"));
        Row(card, "Vitals", vitals.Count == 0 ? "none sent" : E(string.Join(" · ", vitals)));
        Row(card, "Provisional diagnosis", E(diagnosis ?? "none"));
        card.Append($"""</dl><details><summary>Raw FHIR JSON</summary><pre>{E(summary.Bundle.ToJsonString(Indented))}</pre></details></article>""");
        return card.ToString();
    }

    private static void Row(StringBuilder card, string label, string html) => card.Append($"<dt>{E(label)}</dt><dd>{html}</dd>");

    private static string Layout(string title, string body, DateTimeOffset now, bool live) => $"""
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        {(live ? "<meta http-equiv=\"refresh\" content=\"5\">" : "")}<title>{E(title)}</title><style>{Style}</style></head>
        <body><header><h1>{E(title)}</h1><p>A stand-in for eHealth Kerala in the TriageHub demo. Synthetic data only, kept in memory; not the real eHealth system. {When(now)} IST</p></header>
        <main>{body}</main></body></html>
        """;

    private static string When(DateTimeOffset at) => at.ToOffset(Ist).ToString("d MMM yyyy, HH:mm:ss", CultureInfo.InvariantCulture);

    private static string When(string? iso) =>
        DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? When(at) + " IST" : "not given";

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string E(string? text) => Html.Encode(text ?? "");

    private static string Url(string text) => Uri.EscapeDataString(text);
}
